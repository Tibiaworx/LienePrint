"""Simulated DHP700: checks our USB traffic strictly and answers like the printer does."""
import json
import re
import struct


class FakeTransport:
    def __init__(self, state="20", split_replies=False, reject_data=False):
        self.state, self.split, self.reject = state, split_replies, reject_data
        self.inbox, self.jobs, self.calls, self.closed, self.polls = [], {}, [], False, 0

    def _reply(self, data):
        self.inbox += [data[:7], data[7:]] if self.split else [data]

    def write(self, b):
        assert not self.closed
        if b.startswith(b"cmd json\n"):
            req = json.loads(b[9:])
            self.calls.append(req)
            m, p = req["method"], req["params"]
            if m == "get-prop":
                res = [{"printer-state": self.state, "printer-sub-state": "0", "printer-state-alerts": [7] if self.state == "60" else []}
                       .get(k, "x") for k in p]
            elif m in ("print-job", "combo-job"):
                parts = [p] if m == "print-job" else [x["params"] for x in p]
                job = 41 + len(self.jobs)
                self.jobs[job] = {"want": sum(x["file-size"] for x in parts), "data": b"", "parts": parts}
                res = {"job_id": job}
            elif m == "get-job-info":
                self.polls += 1
                res = [{"job-state": 5 if self.polls < 2 else 9, "job-sub-state": 1, "cut-contours": 3, "cutting-progress": 1}]
            elif m == "resume-printer":
                self.state, res = "20", "ok"
            else:
                self._reply(json.dumps({"id": req["id"], "error": {"code": -1}}).encode())
                return len(b)
            self._reply(json.dumps({"id": req["id"], "result": res}).encode())
        else:
            h = re.match(rb"cmd data EXTLEN=(\d+)\n", b)
            n, body = int(h[1]), b[h.end():]
            assert len(body) == n + 4 and 0 < n <= 10215
            job = self.jobs[struct.unpack("<i", body[:4])[0]]
            job["data"] += body[4:]
            self._reply(b"cmd data EXTLEN=%d %s\r\n" % (n, b"ERR" if self.reject else b"OK"))
        return len(b)

    def read(self, timeout_ms):
        return self.inbox.pop(0) if self.inbox else b""

    def close(self):
        self.closed = True
