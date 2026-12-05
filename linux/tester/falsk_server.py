"""Falsk Supabase för integrationstestet: device_pair, device_sync och "styr" (ändrar svaren)."""
import http.server, json, sys
PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 8978
S = {"min": 60, "locked": False, "changed": None, "extra": 0, "mine": 0, "tokens": set()}
class H(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        b = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        p = self.path.rsplit("/", 1)[-1]
        code, ut = 200, None
        if p == "device_pair":
            if b["p_code"] == "ABCD-EFGH":
                S["tokens"].add("tok"); ut = {"device_id": "d1", "token": "tok", "child_name": "Testbarn"}
            else: code, ut = 400, {"message": "Koden är fel eller har gått ut"}
        elif p == "device_sync":
            if b["p_token"] not in S["tokens"]: code, ut = 400, {"message": "Datorn är inte kopplad"}
            else:
                S["mine"] = max(S["mine"], b["p_seconds"])
                ut = {"child_name": "Testbarn", "weekday_minutes": S["min"], "weekend_minutes": S["min"], "day": b["p_day"],
                      "extra_minutes": S["extra"], "locked": S["locked"], "changed_at": S["changed"], "used_seconds": S["mine"], "my_seconds": S["mine"]}
        elif p == "styr":  # testkontroll
            S.update(b); ut = {"ok": True}
        d = json.dumps(ut).encode(); self.send_response(code); self.send_header("Content-Length", str(len(d))); self.end_headers(); self.wfile.write(d)
    def log_message(self, *a): pass
http.server.ThreadingHTTPServer(("127.0.0.1", PORT), H).serve_forever()
