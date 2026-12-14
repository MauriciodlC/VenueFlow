#!/usr/bin/env python3
"""Smoke test for a deployed VenueFlow (staging) through its public web origin.

Walks the guest path a release must not break, using only the standard library:

  1. the web server answers /healthz and serves the Vue app
  2. plain HTTP is redirected to HTTPS (skipped with --no-https, e.g. locally)
  3. the API answers /api/info through the web server's /api/ proxy
  4. search -> venue -> availability finds a bookable slot
  5. the guest signs in, quotes, holds and confirms one seat
  6. the booking reads back confirmed; the guest cancels it and the seat is free again
  7. the natural-language search box fails safely: with the model off it answers
     503 intent_unavailable (or 200 with the mock) and booking above still worked
  8. the guest is refused the operations status; the admin reads it and the
     alerts are printed (--require-ops-ok fails on any alert, --admin '' skips it)

It books and cancels one real seat, so it only runs against a demo-seeded staging
database. Usage:

  VENUEFLOW_DEMO_PASSWORD=... python3 scripts/staging_smoke.py https://staging.example.com

The password is the seeded demo accounts' (`terraform output -raw demo_password`).
A self-signed local edge can be trusted with SSL_CERT_FILE=<its certificate>.
Exit code 0 when every check passed, 1 on the first failed check, 2 on bad usage.
"""

from __future__ import annotations

import argparse
import datetime as dt
import http.client
import http.cookiejar
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid


class CheckFailed(Exception):
    pass


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class Session:
    def __init__(self, base: str, timeout: float) -> None:
        self.base = base.rstrip("/")
        self.timeout = timeout
        self.cookies = http.cookiejar.CookieJar()
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.cookies))

    def call(self, method: str, path: str, body: object | None = None, headers: dict[str, str] | None = None):
        data = None if body is None else json.dumps(body).encode()
        request = urllib.request.Request(
            self.base + path,
            data=data,
            method=method,
            headers={"Content-Type": "application/json", "Accept": "application/json", **(headers or {})},
        )
        try:
            with self.opener.open(request, timeout=self.timeout) as response:
                return response.status, _decode(response.read(), response.headers), response.headers
        except urllib.error.HTTPError as error:
            return error.code, _decode(error.read(), error.headers), error.headers


def _decode(raw: bytes, headers) -> object:
    if not raw:
        return None
    if "json" in (headers.get("Content-Type") or ""):
        return json.loads(raw)
    return raw.decode("utf-8", "replace")


passed = 0


def check(condition: bool, label: str) -> None:
    global passed
    if not condition:
        raise CheckFailed(label)
    passed += 1
    print(f"ok   {label}")


def find_slot(session: Session, days_ahead: int, search_days: int):
    """First venue/room/slot with a free seat, looking up to search_days ahead."""
    today = dt.date.today()
    for offset in range(days_ahead, days_ahead + search_days):
        day = (today + dt.timedelta(days=offset)).isoformat()
        status, found, _ = session.call("GET", f"/api/venues?date={day}&guests=1&pageSize=20")
        if offset == days_ahead:
            check(status == 200, f"search for {day} answers 200")
        if status != 200:
            continue
        for venue in found["items"]:
            if not venue.get("availableSlotCount"):
                continue
            status, availability, _ = session.call("GET", f"/api/venues/{venue['id']}/availability?date={day}&guests=1")
            if status != 200:
                continue
            for room in availability["rooms"]:
                for slot in room["slots"]:
                    if slot["seatsLeft"] >= 1:
                        return venue, room, slot, day
    return None


def seats_left(session: Session, venue_id: str, room_id: str, day: str, start_utc: str) -> int | None:
    status, availability, _ = session.call("GET", f"/api/venues/{venue_id}/availability?date={day}&guests=1")
    if status != 200:
        return None
    for room in availability["rooms"]:
        if room["roomId"] == room_id:
            for slot in room["slots"]:
                if slot["startUtc"] == start_utc:
                    return slot["seatsLeft"]
    return 0


def run(args: argparse.Namespace, password: str) -> None:
    base = args.base_url.rstrip("/")
    parsed = urllib.parse.urlsplit(base)
    web = Session(base, args.timeout)

    status, body, _ = web.call("GET", "/healthz")
    check(status == 200 and str(body).strip() == "ok", "web /healthz answers ok")
    status, page, headers = web.call("GET", "/", headers={"Accept": "text/html"})
    check(status == 200 and '<div id="app">' in str(page), "web serves the Vue app")
    check(headers.get("X-Frame-Options") == "DENY", "web sends X-Frame-Options DENY")

    if not args.no_https:
        check(parsed.scheme == "https", "base URL is https")
        plain = urllib.request.build_opener(NoRedirect())
        plain_origin = (args.plain_http_origin or f"http://{parsed.hostname}").rstrip("/")
        try:
            plain.open(f"{plain_origin}/api/info", timeout=args.timeout)
            check(False, "plain HTTP is redirected to HTTPS")
        except urllib.error.HTTPError as error:
            location = error.headers.get("Location") or ""
            check(error.code in (301, 302, 307, 308) and location.startswith("https://"), "plain HTTP is redirected to HTTPS")
        status, _, headers = web.call("GET", "/api/info")
        check("max-age=" in (headers.get("Strict-Transport-Security") or ""), "API answers with HSTS")

    status, info, _ = web.call("GET", "/api/info")
    check(status == 200 and info["name"] == "venueflow-api", f"API /api/info through the proxy (version {info.get('version') if isinstance(info, dict) else '?'})")

    found = find_slot(web, args.days_ahead, args.search_days)
    check(found is not None, "search finds a bookable slot")
    venue, room, slot, day = found
    print(f"     slot: {venue['name']} / {room['name']} {slot['localStart']} ({venue['timeZoneId']})")

    status, _, _ = web.call("POST", "/api/auth/login", {"email": args.guest, "password": password})
    check(status == 200, "guest signs in")
    status, me, _ = web.call("GET", "/api/auth/me")
    check(status == 200 and me.get("role") == "guest", "session cookie works through the proxy")

    before = seats_left(web, venue["id"], room["roomId"], day, slot["startUtc"])
    run_id = uuid.uuid4().hex[:12]
    status, quote, _ = web.call(
        "POST", "/api/quotes", {"venueId": venue["id"], "roomId": room["roomId"], "startUtc": slot["startUtc"], "partySize": 1}
    )
    check(status == 201, "quote created")
    status, hold, _ = web.call("POST", "/api/holds", {"quoteId": quote["id"]}, {"Idempotency-Key": f"smoke-{run_id}-hold"})
    check(status == 201, "hold created")
    check(seats_left(web, venue["id"], room["roomId"], day, slot["startUtc"]) == before - 1, "hold takes one seat")
    status, booking, _ = web.call(
        "POST", "/api/bookings/confirm", {"holdId": hold["id"]}, {"Idempotency-Key": f"smoke-{run_id}-confirm"}
    )
    check(status == 201, "booking confirmed")
    status, replay, headers = web.call(
        "POST", "/api/bookings/confirm", {"holdId": hold["id"]}, {"Idempotency-Key": f"smoke-{run_id}-confirm"}
    )
    check(status == 200 and headers.get("Idempotent-Replayed") == "true" and replay["id"] == booking["id"], "repeated confirm replays")
    status, read_back, _ = web.call("GET", f"/api/bookings/{booking['id']}")
    check(status == 200 and read_back["status"].lower() == "confirmed", "booking reads back confirmed")

    status, _, _ = web.call("POST", f"/api/bookings/{booking['id']}/cancel")
    check(status == 201, "guest cancels the booking")
    check(seats_left(web, venue["id"], room["roomId"], day, slot["startUtc"]) == before, "seat is free again")
    status, history, _ = web.call("GET", f"/api/bookings/{booking['id']}/history")
    check(status == 200 and history[0]["toStatus"].lower() == "confirmed" and len(history) >= 2, "history records confirm and cancel")

    status, intent, _ = web.call("POST", "/api/search/parse-intent", {"query": "a room for 4 tomorrow", "timeZone": "Europe/Madrid"})
    if status == 503:
        check(intent.get("code") == "intent_unavailable", "model off: parse-intent answers 503 intent_unavailable, booking unaffected")
    else:
        check(status == 200 and intent.get("verifiedAvailability") is False, "model on: suggestions are marked unverified")

    status, _, _ = web.call("GET", "/api/admin/operations/status")
    check(status == 403, "guest is refused the operations status")

    status, _, _ = web.call("POST", "/api/auth/logout")
    check(status in (200, 204), "guest signs out")

    if args.admin:
        status, _, _ = web.call("POST", "/api/auth/login", {"email": args.admin, "password": password})
        check(status == 200, "admin signs in")
        status, ops, headers = web.call("GET", "/api/admin/operations/status")
        check(status == 200 and ops.get("status") in ("ok", "alert") and headers.get("Cache-Control") == "no-store", "operations status answers")
        alerts = ", ".join(f"{alert['code']}={alert['count']}" for alert in ops.get("alerts", [])) or "none"
        check(ops["status"] == "ok" or not args.require_ops_ok, f"operations status is {ops['status']} (alerts: {alerts})")
        status, _, _ = web.call("POST", "/api/auth/logout")
        check(status in (200, 204), "admin signs out")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("base_url", help="public web origin, e.g. https://staging.example.com")
    parser.add_argument("--guest", default="guest@example.test", help="demo guest account (default: %(default)s)")
    parser.add_argument("--admin", default="admin@example.test", help="demo admin account for the operations status; empty skips it (default: %(default)s)")
    parser.add_argument("--require-ops-ok", action="store_true", help="fail when the operations status reports an alert")
    parser.add_argument(
        "--plain-http-origin", help="where plain HTTP is answered (default: http://<host of base_url>); for local edges on other ports"
    )
    parser.add_argument("--no-https", action="store_true", help="skip the HTTPS checks (local stacks only)")
    parser.add_argument("--days-ahead", type=int, default=10, help="first day searched (default: %(default)s, keeps the full-refund window)")
    parser.add_argument("--search-days", type=int, default=14, help="days searched for a free slot (default: %(default)s)")
    parser.add_argument("--timeout", type=float, default=15.0, help="seconds per request (default: %(default)s)")
    args = parser.parse_args()

    password = os.environ.get("VENUEFLOW_DEMO_PASSWORD", "")
    if not password:
        print("error: set VENUEFLOW_DEMO_PASSWORD to the demo accounts' password", file=sys.stderr)
        return 2
    if not args.base_url.startswith(("http://", "https://")):
        print("error: base_url must start with http:// or https://", file=sys.stderr)
        return 2

    try:
        run(args, password)
    except CheckFailed as failure:
        print(f"FAIL {failure}", file=sys.stderr)
        return 1
    except (urllib.error.URLError, http.client.HTTPException, TimeoutError) as error:
        print(f"FAIL could not reach {args.base_url}: {type(error).__name__}", file=sys.stderr)
        return 1
    print(f"{passed} checks passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
