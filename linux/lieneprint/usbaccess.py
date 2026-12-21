"""One-time USB permission setup: installs a udev rule so the logged-in user may use the printer."""
import shutil
import subprocess

from .device import PID, VID

RULE_PATH = "/etc/udev/rules.d/70-liene-dhp700.rules"
RULE = ('# Liene DHP700 photo printer: allow the logged-in user to use it (LienePrint)\n'
        'SUBSYSTEM=="usb", ENV{DEVTYPE}=="usb_device", ATTR{idVendor}=="%04x", ATTR{idProduct}=="%04x", '
        'MODE="0660", TAG+="uaccess"\n' % (VID, PID))
SCRIPT = ("set -e; printf '%%s' \"$1\" > %s; chmod 644 %s; udevadm control --reload-rules; "
          "udevadm trigger --subsystem-match=usb --attr-match=idVendor=%04x --action=add; udevadm settle -t 5 || true"
          % (RULE_PATH, RULE_PATH, VID))


def install():
    """Ask for the admin password and install the rule. Returns an error text, or None if it worked."""
    if not shutil.which("pkexec"):
        return "pkexec is not installed. As root, create %s containing:\n\n%s" % (RULE_PATH, RULE)
    r = subprocess.run(["pkexec", "/bin/sh", "-c", SCRIPT, "sh", RULE], capture_output=True, text=True)
    if r.returncode in (126, 127):
        return "Setup was cancelled."
    return None if r.returncode == 0 else "Setup failed: " + (r.stderr.strip() or "code %d" % r.returncode)
