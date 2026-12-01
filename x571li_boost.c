// SPDX-License-Identifier: GPL-2.0-only
#include <linux/acpi.h>
#include <linux/delay.h>
#include <linux/device.h>
#include <linux/dmi.h>
#include <linux/io.h>
#include <linux/ioport.h>
#include <linux/jiffies.h>
#include <linux/module.h>
#include <linux/mutex.h>
#include <linux/pci.h>
#include <linux/platform_device.h>
#include <linux/reboot.h>
#include <linux/suspend.h>
#include <linux/sysfs.h>
#include <linux/thermal.h>
#include <linux/workqueue.h>

#define FAN_DATA_PORT 0x25c
#define FAN_STATUS_PORT 0x25d
#define FAN_OUTPUT_READY BIT(0)
#define FAN_INPUT_BUSY BIT(1)

#define TABLE_VERSION_CMD 0xbb
#define TABLE_ACCESS_CMD 0xdd
#define TABLE_READ 0x02
#define TABLE_WRITE 0x82
#define TABLE_FAN_COUNT 0x30
#define TABLE_FAN_MODE 0x31
#define TABLE_FAN_INDEX 0x32
#define TABLE_FAN_DUTY 0x35
#define AUTO_MODE 0
#define MANUAL_MODE 1
#define FAN_COUNT 2
#define FULL_DUTY 255
#define MAX_BOOST_SECONDS 120
#define SILENCE_START_TEMP 60000
#define SILENCE_FIRMWARE_TEMP 70000
#define SILENCE_DUTY 102
#define AUTO_START_TEMP 70000
#define AUTO_STOP_TEMP 65000
#define AUTO_URGENT_TEMP 80000
#define AUTO_DELAY (10 * HZ)
#define EC_TEMP_FIELD "\\_SB.PCI0.LPCB.EC0.CTMP"

enum fan_mode { FAN_FIRMWARE, FAN_AUTO, FAN_SILENCE, FAN_PERFORMANCE };

static const char *const mode_names[] = { "firmware", "auto", "silence", "performance" };

static DEFINE_MUTEX(mailbox_lock);
static struct platform_device *boost_device;
static unsigned long expires_at;
static bool override_active;
static bool timed_boost;
static bool suspended;
static enum fan_mode selected_mode;
static int applied_duty = -1;
static bool auto_above_threshold, auto_cooling;
static unsigned long auto_started_at;

static int wait_status(u8 mask, bool set)
{
	int attempt;
	u8 status;

	for (attempt = 0; attempt < 200; attempt++) {
		status = inb(FAN_STATUS_PORT);
		if (status == 0xff)
			return -ENODEV;
		if (!!(status & mask) == set)
			return 0;
		usleep_range(100, 200);
	}
	return -ETIMEDOUT;
}

static int send_byte(u16 port, u8 value)
{
	int ret = wait_status(FAN_INPUT_BUSY, false);

	if (!ret)
		outb(value, port);
	return ret;
}

static int mailbox(u8 command, const u8 *args, size_t len, bool read)
{
	size_t i;
	int ret;

	/* A late reply from a previous transaction must not become our reply. */
	if (inb(FAN_STATUS_PORT) & FAN_OUTPUT_READY)
		return -EBUSY;

	ret = send_byte(FAN_STATUS_PORT, 0xff);
	if (!ret)
		ret = send_byte(FAN_STATUS_PORT, command);
	for (i = 0; !ret && i < len; i++)
		ret = send_byte(FAN_DATA_PORT, args[i]);
	if (ret)
		return ret;

	ret = wait_status(read ? FAN_OUTPUT_READY : FAN_INPUT_BUSY, read);
	if (ret || !read)
		return ret;
	return inb(FAN_DATA_PORT);
}

static int table_read(u8 reg)
{
	const u8 args[] = { TABLE_READ, reg, 0 };

	return mailbox(TABLE_ACCESS_CMD, args, sizeof(args), true);
}

static int table_write(u8 reg, u8 value)
{
	const u8 args[] = { TABLE_WRITE, reg, value };

	return mailbox(TABLE_ACCESS_CMD, args, sizeof(args), false);
}

static int restore_auto_locked(void)
{
	int ret;

	if (!override_active)
		return 0;

	/* Clear a pending late reply so a failed transaction cannot block recovery. */
	if (inb(FAN_STATUS_PORT) & FAN_OUTPUT_READY)
		inb(FAN_DATA_PORT);

	ret = table_write(TABLE_FAN_MODE, AUTO_MODE);
	if (!ret) {
		ret = table_read(TABLE_FAN_MODE);
		if (ret == AUTO_MODE) {
			override_active = false;
			applied_duty = -1;
			module_put(THIS_MODULE);
			return 0;
		}
	}
	return ret < 0 ? ret : -EIO;
}

static void update_fans(struct work_struct *work);
static DECLARE_DELAYED_WORK(fan_work, update_fans);

static int set_duty_locked(u8 duty)
{
	int channel, ret;

	if (override_active && applied_duty == duty)
		return 0;

	if (!override_active) {
		ret = table_read(TABLE_FAN_MODE);
		if (ret != AUTO_MODE)
			return ret < 0 ? ret : -EBUSY;

		if (!try_module_get(THIS_MODULE))
			return -ENODEV;

		override_active = true;
	}

	applied_duty = -1;
	ret = table_write(TABLE_FAN_MODE, MANUAL_MODE);
	for (channel = 0; !ret && channel < FAN_COUNT; channel++) {
		ret = table_write(TABLE_FAN_INDEX, channel);
		if (!ret)
			ret = table_write(TABLE_FAN_DUTY, duty);
	}
	if (!ret && table_read(TABLE_FAN_MODE) != MANUAL_MODE)
		ret = -EIO;

	for (channel = 0; !ret && channel < FAN_COUNT; channel++) {
		ret = table_write(TABLE_FAN_INDEX, channel);
		if (!ret && table_read(TABLE_FAN_DUTY) != duty)
			ret = -EIO;
	}
	if (!ret)
		applied_duty = duty;
	return ret;
}

static int monitored_temperature(void)
{
	struct thermal_zone_device *zone;
	struct pci_dev *gpu;
	unsigned long long controller_temp;
	bool gpu_off;
	int package_temp;

	/* With the discrete GPU powered, its temperature belongs to firmware. */
	gpu = pci_get_domain_bus_and_slot(0, 1, PCI_DEVFN(0, 0));
	if (!gpu)
		return -1;
	gpu_off = READ_ONCE(gpu->current_state) == PCI_D3cold;
	pci_dev_put(gpu);
	if (!gpu_off)
		return -1;

	zone = thermal_zone_get_zone_by_name("x86_pkg_temp");
	if (IS_ERR(zone) || thermal_zone_get_temp(zone, &package_temp) ||
	    package_temp < 0 ||
	    ACPI_FAILURE(acpi_evaluate_integer(NULL, EC_TEMP_FIELD, NULL,
					      &controller_temp)) ||
	    !controller_temp || controller_temp > 110)
		return -1;

	return max(package_temp, (int)controller_temp * 1000);
}

static void reset_auto(void)
{
	auto_above_threshold = false;
	auto_cooling = false;
}

static int auto_duty(int temperature, unsigned long now)
{
	if (temperature < 0) {
		reset_auto();
		return -1;
	}
	if (temperature >= AUTO_URGENT_TEMP) {
		auto_cooling = true;
		return FULL_DUTY;
	}
	if (temperature < AUTO_STOP_TEMP)
		auto_cooling = false;
	if (auto_cooling)
		return SILENCE_DUTY;
	if (temperature <= AUTO_START_TEMP) {
		auto_above_threshold = false;
		return 0;
	}
	if (!auto_above_threshold) {
		auto_started_at = now;
		auto_above_threshold = true;
	}
	if (time_after_eq(now, auto_started_at + AUTO_DELAY))
		auto_cooling = true;
	return auto_cooling ? SILENCE_DUTY : 0;
}

static int apply_mode_locked(void)
{
	int duty, temperature, ret;

	if (suspended)
		return -EBUSY;

	if (timed_boost && time_after_eq(jiffies, expires_at))
		timed_boost = false;

	if (timed_boost || selected_mode == FAN_PERFORMANCE)
		duty = FULL_DUTY;
	else if (selected_mode == FAN_AUTO)
		duty = auto_duty(monitored_temperature(), jiffies);
	else if (selected_mode == FAN_SILENCE) {
		temperature = monitored_temperature();
		duty = temperature < 0 || temperature >= SILENCE_FIRMWARE_TEMP ? -1 :
			temperature < SILENCE_START_TEMP ? 0 : SILENCE_DUTY;
	} else
		duty = -1;

	ret = duty < 0 ? restore_auto_locked() : set_duty_locked(duty);
	if (ret) {
		timed_boost = false;
		selected_mode = FAN_FIRMWARE;
		reset_auto();
		if (restore_auto_locked())
			mod_delayed_work(system_wq, &fan_work, 1);
	} else if (selected_mode == FAN_SILENCE || selected_mode == FAN_AUTO) {
		mod_delayed_work(system_wq, &fan_work, max(1, HZ / 4));
	} else if (timed_boost) {
		mod_delayed_work(system_wq, &fan_work,
				 time_after(expires_at, jiffies) ? expires_at - jiffies : 1);
	} else {
		cancel_delayed_work(&fan_work);
	}
	return ret;
}

static void update_fans(struct work_struct *work)
{
	mutex_lock(&mailbox_lock);
	if (!suspended && apply_mode_locked())
		dev_err_ratelimited(&boost_device->dev, "fan control failed; restoring firmware control\n");
	mutex_unlock(&mailbox_lock);
}

static ssize_t boost_seconds_show(struct device *dev,
				  struct device_attribute *attr, char *buf)
{
	unsigned long now, remaining = 0;
	bool restoring;

	mutex_lock(&mailbox_lock);
	now = jiffies;
	restoring = (selected_mode == FAN_FIRMWARE && override_active && !timed_boost) ||
		    (timed_boost && !time_before(now, expires_at));
	if (timed_boost && !restoring)
		remaining = DIV_ROUND_UP(expires_at - now, HZ);
	mutex_unlock(&mailbox_lock);

	if (restoring)
		return -EAGAIN;
	return sysfs_emit(buf, "%lu\n", remaining);
}

static ssize_t boost_seconds_store(struct device *dev,
				   struct device_attribute *attr,
				   const char *buf, size_t count)
{
	unsigned int seconds;
	int ret;

	ret = kstrtouint(buf, 10, &seconds);
	if (ret)
		return ret;
	if (seconds > MAX_BOOST_SECONDS)
		return -ERANGE;

	mutex_lock(&mailbox_lock);
	if (suspended) {
		ret = -EBUSY;
	} else {
		selected_mode = FAN_FIRMWARE;
		reset_auto();
		timed_boost = seconds != 0;
		expires_at = jiffies + seconds * HZ;
		ret = apply_mode_locked();
	}
	mutex_unlock(&mailbox_lock);
	return ret ? ret : count;
}

static DEVICE_ATTR_RW(boost_seconds);

static ssize_t fan_mode_show(struct device *dev, struct device_attribute *attr,
			    char *buf)
{
	enum fan_mode mode;

	mutex_lock(&mailbox_lock);
	mode = selected_mode;
	mutex_unlock(&mailbox_lock);
	return sysfs_emit(buf, "%s\n", mode_names[mode]);
}

static ssize_t fan_mode_store(struct device *dev, struct device_attribute *attr,
			     const char *buf, size_t count)
{
	int mode = sysfs_match_string(mode_names, buf);
	int ret;

	if (mode < 0)
		return mode;

	mutex_lock(&mailbox_lock);
	if (suspended) {
		ret = -EBUSY;
	} else {
		if (selected_mode != mode)
			reset_auto();
		selected_mode = mode;
		timed_boost = false;
		ret = apply_mode_locked();
	}
	mutex_unlock(&mailbox_lock);
	return ret ? ret : count;
}

static DEVICE_ATTR_RW(fan_mode);

static ssize_t fan_duty_show(struct device *dev, struct device_attribute *attr,
			    char *buf)
{
	int duty;

	mutex_lock(&mailbox_lock);
	duty = override_active && applied_duty < 0 ? -2 : applied_duty;
	mutex_unlock(&mailbox_lock);
	return sysfs_emit(buf, "%d\n", duty);
}

static DEVICE_ATTR_RO(fan_duty);

static struct attribute *controls_attrs[] = {
	&dev_attr_boost_seconds.attr,
	&dev_attr_fan_mode.attr,
	&dev_attr_fan_duty.attr,
	NULL,
};
ATTRIBUTE_GROUPS(controls);

static int pause_fans(void)
{
	int ret;

	mutex_lock(&mailbox_lock);
	selected_mode = FAN_FIRMWARE;
	reset_auto();
	timed_boost = false;
	ret = apply_mode_locked();
	suspended = ret == 0;
	mutex_unlock(&mailbox_lock);
	return ret;
}

static int suspend_boost(struct notifier_block *nb, unsigned long event, void *data)
{
	switch (event) {
	case PM_SUSPEND_PREPARE:
	case PM_HIBERNATION_PREPARE:
	case PM_RESTORE_PREPARE:
		return notifier_from_errno(pause_fans());
	case PM_POST_SUSPEND:
	case PM_POST_HIBERNATION:
	case PM_POST_RESTORE:
		mutex_lock(&mailbox_lock);
		suspended = false;
		mutex_unlock(&mailbox_lock);
		break;
	}
	return NOTIFY_DONE;
}

static int reboot_boost(struct notifier_block *nb, unsigned long event, void *data)
{
	pause_fans();
	return NOTIFY_DONE;
}

static struct notifier_block suspend_nb = {
	.notifier_call = suspend_boost,
};

static struct notifier_block reboot_nb = {
	.notifier_call = reboot_boost,
};

static int __init x571li_boost_init(void)
{
	const u8 version_arg = 0x50;
	int ret;

	if (!dmi_match(DMI_SYS_VENDOR, "ASUSTeK COMPUTER INC.") ||
	    !dmi_match(DMI_BOARD_NAME, "X571LI") ||
	    !dmi_match(DMI_BIOS_VERSION, "X571LI.311"))
		return -ENODEV;

	if (!request_region(FAN_DATA_PORT, 2, KBUILD_MODNAME))
		return -EBUSY;

	ret = mailbox(TABLE_VERSION_CMD, &version_arg, 1, true);
	if (ret != 17 || table_read(TABLE_FAN_COUNT) != FAN_COUNT) {
		ret = -ENODEV;
		goto release_ports;
	}

	boost_device = platform_device_register_simple("x571li-boost", PLATFORM_DEVID_NONE,
						      NULL, 0);
	if (IS_ERR(boost_device)) {
		ret = PTR_ERR(boost_device);
		goto release_ports;
	}
	ret = register_pm_notifier(&suspend_nb);
	if (ret)
		goto unregister_device;
	ret = register_reboot_notifier(&reboot_nb);
	if (ret)
		goto unregister_suspend;
	ret = device_add_groups(&boost_device->dev, controls_groups);
	if (!ret)
		return 0;

	unregister_reboot_notifier(&reboot_nb);
unregister_suspend:
	unregister_pm_notifier(&suspend_nb);
unregister_device:
	platform_device_unregister(boost_device);
release_ports:
	release_region(FAN_DATA_PORT, 2);
	return ret;
}

static void __exit x571li_boost_exit(void)
{
	device_remove_groups(&boost_device->dev, controls_groups);
	unregister_reboot_notifier(&reboot_nb);
	unregister_pm_notifier(&suspend_nb);
	cancel_delayed_work_sync(&fan_work);
	platform_device_unregister(boost_device);
	release_region(FAN_DATA_PORT, 2);
}

module_init(x571li_boost_init);
module_exit(x571li_boost_exit);
MODULE_LICENSE("GPL");
MODULE_DESCRIPTION("Fan modes and timed boost for ASUS VivoBook X571LI BIOS 311");
