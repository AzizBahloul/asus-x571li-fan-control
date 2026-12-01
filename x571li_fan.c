// SPDX-License-Identifier: GPL-2.0-only
#include <linux/acpi.h>
#include <linux/device.h>
#include <linux/dmi.h>
#include <linux/module.h>
#include <linux/mutex.h>
#include <linux/platform_device.h>
#include <linux/sysfs.h>

#define PROFILE_METHOD "\\SFNM"
#define EC_PATH "\\_SB.PCI0.LPCB.EC0."
#define PROFILE_FIELD EC_PATH "TUFA"
#define EC_READY_FIELD EC_PATH "ECOK"

static DEFINE_MUTEX(profile_lock);
static struct platform_device *fan_device;
static acpi_handle profile_method;

static int read_profile(bool *performance)
{
	unsigned long long value;

	if (ACPI_FAILURE(acpi_evaluate_integer(NULL, PROFILE_FIELD, NULL, &value)))
		return -EIO;

	*performance = value != 0;
	return 0;
}

static ssize_t profile_show(struct device *dev, struct device_attribute *attr,
			    char *buf)
{
	bool performance;
	int ret;

	mutex_lock(&profile_lock);
	ret = read_profile(&performance);
	mutex_unlock(&profile_lock);
	if (ret)
		return ret;

	return sysfs_emit(buf, "%s\n", performance ? "performance" : "standard");
}

static ssize_t profile_store(struct device *dev, struct device_attribute *attr,
			     const char *buf, size_t count)
{
	unsigned long long ready;
	bool requested, actual;
	int ret;

	if (sysfs_streq(buf, "standard"))
		requested = false;
	else if (sysfs_streq(buf, "performance"))
		requested = true;
	else
		return -EINVAL;

	mutex_lock(&profile_lock);
	ret = read_profile(&actual);
	if (ret || actual == requested)
		goto out;

	if (ACPI_FAILURE(acpi_evaluate_integer(NULL, EC_READY_FIELD, NULL,
					       &ready)) || !ready) {
		ret = -EIO;
		goto out;
	}

	/* The X571LI.311 DSDT implements SFNM(0) and SFNM(2). */
	if (ACPI_FAILURE(acpi_execute_simple_method(profile_method, NULL,
						    requested ? 2 : 0))) {
		ret = -EIO;
		goto out;
	}

	ret = read_profile(&actual);
	if (!ret && actual != requested)
		ret = -EIO;

out:
	mutex_unlock(&profile_lock);
	return ret ? ret : count;
}

static DEVICE_ATTR_RW(profile);

static ssize_t tachometer_counts_show(struct device *dev,
				     struct device_attribute *attr, char *buf)
{
	unsigned long long first, second;

	if (ACPI_FAILURE(acpi_evaluate_integer(NULL, EC_PATH "FRMS", NULL, &first)) ||
	    ACPI_FAILURE(acpi_evaluate_integer(NULL, EC_PATH "FRS2", NULL, &second)))
		return -EIO;

	return sysfs_emit(buf, "%llu %llu\n", first, second);
}

static DEVICE_ATTR_RO(tachometer_counts);

static struct attribute *fan_attrs[] = {
	&dev_attr_profile.attr,
	&dev_attr_tachometer_counts.attr,
	NULL,
};
ATTRIBUTE_GROUPS(fan);

static int __init x571li_fan_init(void)
{
	struct platform_device_info info = {
		.name = "x571li-fan",
		.id = PLATFORM_DEVID_NONE,
	};
	bool performance;
	int ret;

	if (!dmi_match(DMI_SYS_VENDOR, "ASUSTeK COMPUTER INC.") ||
	    !dmi_match(DMI_BOARD_NAME, "X571LI") ||
	    !dmi_match(DMI_BIOS_VERSION, "X571LI.311"))
		return -ENODEV;

	if (ACPI_FAILURE(acpi_get_handle(NULL, PROFILE_METHOD, &profile_method)))
		return -ENODEV;

	ret = read_profile(&performance);
	if (ret)
		return ret;

	fan_device = platform_device_register_full(&info);
	if (IS_ERR(fan_device))
		return PTR_ERR(fan_device);

	ret = device_add_groups(&fan_device->dev, fan_groups);
	if (ret)
		platform_device_unregister(fan_device);

	return ret;
}

static void __exit x571li_fan_exit(void)
{
	device_remove_groups(&fan_device->dev, fan_groups);
	platform_device_unregister(fan_device);
}

module_init(x571li_fan_init);
module_exit(x571li_fan_exit);
MODULE_LICENSE("GPL");
MODULE_DESCRIPTION("ASUS VivoBook X571LI BIOS 311 fan profile control");
