"""USB link to the Liene DHP700 (Hannto "perilla") printer, using libusb directly.

  command : "cmd json\n" + {"method":...,"params":...,"id":N}   -> JSON reply
  data    : "cmd data EXTLEN=<n>\n" + <job id, 4 bytes LE> + <n bytes>   -> "cmd data EXTLEN=<n> OK\r\n"
  job     : combo-job [print-job, cut-job]; payload = cut file (PLT) followed by the JPEG.

Everything uses USB interface 2: bulk OUT endpoint 0x06, bulk IN endpoint 0x86.
"""
import json
import struct
import threading
import time
from dataclasses import dataclass

VID, PID = 0x302C, 0x3101
INTERFACE, EP_OUT, EP_IN = 2, 0x06, 0x86
CHUNK = 10215


class PrinterError(Exception):
    pass


class NotFound(PrinterError):
    pass


class NoAccess(PrinterError):
    """The printer is there, but this user may not open it (missing udev rule)."""


@dataclass(frozen=True)
class Media:
    name: str
    size: int
    type: int
    w: int
    h: int
    can_cut: bool


PHOTO_4X6 = Media("6x4 photo paper (no cutting)", 5012, 2010, 1200, 1800, False)
STICKER_4X7 = Media("4x7 sticker sheet", 5013, 2030, 1200, 2100, True)


class UsbTransport:
    def __init__(self):
        import libusb_package
        import usb.core
        import usb.util
        self._usb = usb
        self.dev = None
        backend = libusb_package.get_libusb1_backend()
        if backend is None:
            raise PrinterError("Could not load the USB library.")
        dev = usb.core.find(idVendor=VID, idProduct=PID, backend=backend)
        if dev is None:
            raise NotFound("Printer not found. Is it switched on and plugged in?")
        try:
            try:
                if dev.is_kernel_driver_active(INTERFACE):
                    dev.detach_kernel_driver(INTERFACE)
            except NotImplementedError:
                pass
            usb.util.claim_interface(dev, INTERFACE)
        except usb.core.USBError as e:
            usb.util.dispose_resources(dev)
            if e.errno == 13:
                raise NoAccess("No permission to use the printer.") from e
            if e.errno == 16:
                raise PrinterError("The printer is in use by another program.") from e
            raise PrinterError("Could not open the printer: %s" % e) from e
        self.dev = dev

    def write(self, data):
        try:
            n = self.dev.write(EP_OUT, data, timeout=10000)
        except self._usb.core.USBError as e:
            raise PrinterError("USB write failed: %s" % e) from e
        if n != len(data):
            raise PrinterError("USB write was cut short (%d of %d bytes)." % (n, len(data)))

    def read(self, timeout_ms):
        """Next chunk of bytes, or b"" if nothing arrived in time."""
        try:
            return bytes(self.dev.read(EP_IN, 65536, timeout=timeout_ms))
        except self._usb.core.USBTimeoutError:
            return b""
        except self._usb.core.USBError as e:
            raise PrinterError("USB read failed: %s" % e) from e

    def close(self):
        if self.dev is not None:
            try:
                self._usb.util.release_interface(self.dev, INTERFACE)
            except self._usb.core.USBError:
                pass
            self._usb.util.dispose_resources(self.dev)
            self.dev = None


def _json(text):
    try:
        return json.loads(text)
    except ValueError:
        return None


class Printer:
    def __init__(self, transport=None, log=None):
        self.log = log or (lambda s: None)
        self.quiet = False
        self._id = 0
        self.t = transport or UsbTransport()

    def _read_reply(self, done, timeout_s):
        buf, end = b"", time.monotonic() + timeout_s
        while time.monotonic() < end:
            part = self.t.read(500)
            if not part:
                continue
            buf += part
            text = buf.decode("utf-8", "replace").strip()
            if done(text):
                return text
        if buf:
            return buf.decode("utf-8", "replace").strip()
        raise PrinterError("Printer did not answer (timeout).")

    def call(self, method, params):
        self._id += 1
        req = json.dumps({"method": method, "params": params, "id": self._id}, separators=(",", ":"))
        if not self.quiet:
            self.log("> " + req)
        self.t.write(b"cmd json\n" + req.encode())
        text = self._read_reply(lambda s: _json(s) is not None or "ERR" in s, 8)
        if not self.quiet:
            self.log("< " + text)
        reply = _json(text)
        if not isinstance(reply, dict):
            raise PrinterError("Unexpected answer from the printer: " + text[:200])
        if "error" in reply:
            raise PrinterError("Printer error: " + json.dumps(reply["error"]))
        return reply

    def send_data(self, job_id, payload, progress=lambda pct: None):
        for off in range(0, len(payload), CHUNK):
            part = payload[off:off + CHUNK]
            self.t.write(b"cmd data EXTLEN=%d\n" % len(part) + struct.pack("<i", job_id) + part)
            ack = self._read_reply(lambda s: s.endswith("OK") or "ERR" in s, 10)
            if "ERR" in ack or "OK" not in ack:
                raise PrinterError("Printer rejected a data packet: " + ack[:200])
            progress((off + len(part)) * 100 // len(payload))

    def send_job(self, media, jpg, plt, copies, status=lambda s: None):
        """Start a print (plt=None) or print + cut job. Returns the job id."""
        p = {"channel": 0, "copies": copies, "file-size": len(jpg), "media-size": media.size, "media-type": media.type}
        if plt is not None:
            if not media.can_cut:
                raise PrinterError("This paper can't be cut.")
            p["job-type"] = 600
            r = self.call("combo-job", [{"method": "print-job", "params": p},
                                        {"method": "cut-job", "params": {"file-size": len(plt), "job-type": 600}}])
            payload = plt + jpg
        else:
            p["job-type"] = 0
            r = self.call("print-job", p)
            payload = jpg
        res = r.get("result")
        if not isinstance(res, dict) or "job_id" not in res:
            raise PrinterError("Printer did not accept the job.")
        job = int(res["job_id"])
        status("Sending job %d..." % job)
        self.send_data(job, payload, lambda pct: status("Sending job %d: %d%%" % (job, pct)))
        return job

    def state(self):
        """(state, sub-state, alerts) as strings."""
        r = self.call("get-prop", ["printer-state", "printer-sub-state", "printer-state-alerts"]).get("result")
        v = [",".join(map(str, x)) if isinstance(x, list) else str(x) for x in r] if isinstance(r, list) else []
        return tuple((v + ["", "", ""])[:3])

    def job_info(self, job_id):
        r = self.call("get-job-info", {"job-id": job_id}).get("result")
        return r[0] if isinstance(r, list) and r else None

    def resume(self):
        self.call("resume-printer", {})

    def close(self):
        self.t.close()


OFF, CONNECTING, READY, BUSY, ATTENTION, NOT_FOUND, NO_ACCESS = range(7)


class PrinterLink:
    """One shared connection plus a background status poll that drives the connection indicator."""

    def __init__(self, on_change, log, open_printer=Printer, interval=3.0):
        self._on_change, self._log, self._open, self._interval = on_change, log, open_printer, interval
        self._gate = threading.RLock()
        self._wake = threading.Event()
        self._pr = None
        self._thread = None
        self.wanted = False
        self.state, self.detail = OFF, "Not connected"

    def connect(self):
        self.wanted = True
        self._set(CONNECTING, "Connecting...")
        if self._thread is None:
            self._thread = threading.Thread(target=self._poll, daemon=True)
            self._thread.start()
        self._wake.set()

    def disconnect(self):
        self.wanted = False
        with self._gate:
            self._close()
        self._set(OFF, "Not connected")

    def poke(self):
        self._wake.set()

    def _close(self):
        if self._pr is not None:
            try:
                self._pr.close()
            except Exception:
                pass
            self._pr = None

    def use(self, work):
        """Run work(printer), connecting if needed. A failure drops the connection so the next use reopens it."""
        with self._gate:
            if not self.wanted:
                raise PrinterError("Not connected to the printer.")
            if self._pr is None:
                self._pr = self._open(log=self._log)
            try:
                return work(self._pr)
            except Exception:
                self._close()
                raise

    def _set(self, state, detail):
        if (state, detail) != (self.state, self.detail):
            self.state, self.detail = state, detail
            self._on_change()

    @staticmethod
    def _quiet_state(p):
        p.quiet = True
        try:
            return p.state()
        finally:
            p.quiet = False

    def _poll(self):
        while True:
            self._wake.wait(self._interval)
            self._wake.clear()
            if not self.wanted:
                continue
            try:
                state, _, alert = self.use(self._quiet_state)
                if not self.wanted:
                    continue
                if state == "20":
                    self._set(READY, "Connected - ready")
                elif state == "60":
                    self._set(ATTENTION, "Needs attention" + (" (alert %s)" % alert if alert else ""))
                else:
                    self._set(BUSY, "Connected - printing" if state == "40" else "Connected - busy")
            except Exception as e:
                if not self.wanted:
                    continue
                if isinstance(e, NoAccess):
                    self._set(NO_ACCESS, "USB access not set up")
                elif isinstance(e, NotFound):
                    self._set(NOT_FOUND, "Printer not found")
                else:
                    self._log("status check failed: %s" % e)
                    self._set(NOT_FOUND, "Can't reach printer - retrying")
