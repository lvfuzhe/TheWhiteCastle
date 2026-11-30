"""Download finished two-player Arena replays of The White Castle from BGA."""

from __future__ import annotations

import argparse
import getpass
import gzip
from http.client import HTTPException
from http.cookiejar import CookieJar
import json
import os
from pathlib import Path
import re
import sys
from tempfile import NamedTemporaryFile
from time import sleep
from urllib.error import HTTPError, URLError
from urllib.parse import parse_qs, urlencode, urlsplit
from urllib.request import HTTPCookieProcessor, HTTPRedirectHandler, Request, build_opener


ROOT = Path(__file__).resolve().parents[1]
BGA = "https://boardgamearena.com"
GAME_ID = "2242"
DEFAULT_STATS_URL = f"{BGA}/gamestats?player=98231251&game_id={GAME_ID}"
DEFAULT_OUTPUT = ROOT / "Logs" / "bga-replays"
TOKEN = re.compile(r"""\brequestToken\s*:\s*['"]([^'"]+)['"]""")


class BgaError(RuntimeError):
    def __init__(self, message, code=None):
        super().__init__(message)
        self.code = str(code) if str(code).isdigit() else None


def bga_url(url):
    parts = urlsplit(url)
    host = parts.hostname or ""
    if (parts.scheme != "https" or parts.username is not None or parts.port not in (None, 443)
            or not (host == "boardgamearena.com" or host.endswith(".boardgamearena.com"))):
        raise ValueError("Expected an HTTPS URL on boardgamearena.com.")
    return parts


class BgaRedirects(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        bga_url(newurl)
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def history_source(url):
    parts = bga_url(url)
    if parts.path.rstrip("/") != "/gamestats":
        raise ValueError("Expected a BGA /gamestats URL.")
    query = parse_qs(parts.query)
    values = query.get("player", [])
    if len(values) != 1 or not re.fullmatch(r"[1-9][0-9]*", values[0]):
        raise ValueError("The history URL must contain one numeric player ID.")
    args = {"player": values[0], "game_id": GAME_ID, "opponent_id": "0", "finished": "1"}
    if query.get("game_id", [GAME_ID]) != [GAME_ID]:
        raise ValueError("The White Castle uses game_id=2242.")
    for key in ("opponent_id", "start_date", "end_date"):
        if key in query:
            value = query[key]
            if len(value) != 1 or not re.fullmatch(r"[0-9]+", value[0]):
                raise ValueError(f"Invalid {key} in the history URL.")
            args[key] = value[0]
    return args


class BgaClient:
    def __init__(self):
        self.opener = build_opener(BgaRedirects(), HTTPCookieProcessor(CookieJar()))
        self.origin = BGA
        self.token = ""

    def request(self, path, form=None):
        req = Request(self.origin + path, None if form is None else urlencode(form).encode("ascii"),
                      headers={"User-Agent": "Mozilla/5.0", "Accept-Encoding": "gzip"})
        if self.token:
            req.add_unredirected_header("X-Request-Token", self.token)
        try:
            with self.opener.open(req, timeout=35) as response:
                body = response.read()
                if response.headers.get("Content-Encoding") == "gzip":
                    body = gzip.decompress(body)
                return response.url, body.decode("utf-8")
        except HTTPError as error:
            raise BgaError(f"{urlsplit(path).path}: HTTP {error.code}") from None
        except (URLError, OSError, HTTPException) as error:
            raise BgaError(f"{urlsplit(path).path}: {error}") from None

    def api(self, path, **form):
        _, body = self.request(path, form)
        try:
            envelope = json.loads(body)
        except json.JSONDecodeError:
            raise BgaError(f"{path}: expected JSON from BGA.") from None
        if not isinstance(envelope, dict) or str(envelope.get("status")) != "1":
            code = envelope.get("code") if isinstance(envelope, dict) else None
            detail = f" (code {code})" if str(code).isdigit() else ""
            raise BgaError(f"{path}: BGA rejected the request{detail}.", code)
        return envelope.get("data")

    def load_session(self):
        url, page = self.request("/account")
        parts = bga_url(url)
        self.origin = f"{parts.scheme}://{parts.netloc}"
        token = TOKEN.search(page)
        if token is None:
            raise BgaError("BGA account page did not provide a session token.")
        self.token = token[1]

    def login(self, username, password):
        self.load_session()
        data = self.api("/account/auth/loginUserWithPassword.html", username=username, password=password,
                        remember_me="false", request_token=self.token)
        if not isinstance(data, dict) or data.get("success") not in (True, "1"):
            raise BgaError("BGA did not accept the login. Check the credentials and the account status.")
        self.load_session()

    def tables(self, source):
        page = 1
        seen = set()
        while True:
            data = self.api("/gamestats/gamestats/getGames.html", **source, page=page, updateStats=0)
            rows = data.get("tables") if isinstance(data, dict) else None
            if not isinstance(rows, list) or any(not isinstance(row, dict) for row in rows):
                raise BgaError("BGA returned an unexpected game history format.")
            if not rows:
                return
            ids = {str(row.get("table_id")) for row in rows}
            if ids <= seen:
                raise BgaError(f"BGA repeated results on history page {page}.")
            seen.update(ids)
            yield from rows
            page += 1

    def logs(self, table_id):
        path = "/archive/archive/logs.html"
        try:
            data = self.api(path, table=table_id, translated="true")
        except BgaError as error:
            if error.code != "100":
                raise
            self.prepare_archive(table_id)
            data = self.api(path, table=table_id, translated="true")
        packets = data.get("logs") if isinstance(data, dict) else None
        if not isinstance(packets, list) or not packets:
            raise BgaError("BGA did not return any replay packets.")
        events = 0
        for packet in packets:
            if not isinstance(packet, dict) or str(packet.get("table_id")) != table_id:
                raise BgaError("BGA returned a replay packet for an unexpected table.")
            payload = packet.get("data")
            if isinstance(payload, str):
                try:
                    payload = json.loads(payload)
                except json.JSONDecodeError:
                    raise BgaError("BGA returned an invalid replay packet.") from None
            if not isinstance(payload, list) or any(not isinstance(item, dict) for item in payload):
                raise BgaError("BGA returned an unexpected replay event format.")
            packet["data"] = payload
            events += len(payload)
        if not events:
            raise BgaError("BGA returned replay packets with no events.")
        return packets, events

    def prepare_archive(self, table_id):
        ready = self.api("/gamereview/gamereview/requestTableArchive.html", table=table_id)
        for _ in range(4):
            if str(ready).lower() in ("true", "1"):
                return
            sleep(5)
            ready = self.api("/gamereview/gamereview/checkTableArchiveReady.html", table=table_id)
        if str(ready).lower() not in ("true", "1"):
            raise BgaError("The BGA replay archive is still being prepared. Run again to retry.")


def arena_duel(row):
    players = str(row.get("players", "")).split(",")
    return (str(row.get("game_id")) == GAME_ID and row.get("game_name") == "thewhitecastle"
            and row.get("arena_win") is not None and str(row.get("cancelled")) == "0"
            and str(row.get("normalend")) == "1" and str(row.get("concede")) == "0"
            and not row.get("bot_player_ids")
            and len(players) == len(set(players)) == 2
            and all(re.fullmatch(r"[1-9][0-9]*", player) for player in players)
            and re.fullmatch(r"[1-9][0-9]*", str(row.get("table_id"))) is not None)


def save_json(path, data):
    stream = NamedTemporaryFile(mode="w", encoding="utf-8", newline="\n", dir=path.parent,
                                suffix=".part", delete=False)
    temp = Path(stream.name)
    try:
        with stream:
            json.dump(data, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def cached_replay(path, table_id):
    if not path.exists():
        return None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except json.JSONDecodeError:
        return None
    if (isinstance(data, dict) and data.get("version") == 1 and data.get("table_id") == table_id
            and isinstance(data.get("packets"), list) and data["packets"]
            and isinstance(data.get("event_count"), int) and data["event_count"] > 0):
        return len(data["packets"]), data["event_count"]
    return None


def collect(client, sources, output, limit, list_only, refresh, append=False, per_source_limit=0):
    output.mkdir(parents=True, exist_ok=True)
    index_path = output / "index.json"
    index = {"version": 1, "game_id": int(GAME_ID), "sources": [], "list_only": list_only, "tables": []}
    if append and index_path.exists():
        index = json.loads(index_path.read_text(encoding="utf-8"))
        if index.get("version") != 1 or str(index.get("game_id")) != GAME_ID or index.get("list_only"):
            raise BgaError("Appending requires a White Castle replay download index.")
    tables = index["tables"]
    entries = {entry["table_id"]: entry for entry in tables}
    if len(entries) != len(tables):
        raise BgaError("The existing index has repeated table IDs.")
    index["sources"] = list(dict.fromkeys([*index["sources"], *(url for url, _ in sources)]))
    index["complete"] = False
    seen = set()
    failures = 0
    try:
        for url, source in sources:
            source_seen = set()
            for row in client.tables(source):
                table_id = str(row.get("table_id"))
                if table_id in source_seen or not arena_duel(row):
                    continue
                source_seen.add(table_id)
                if table_id not in seen:
                    seen.add(table_id)
                    if table_id not in entries:
                        entry = {"table_id": table_id, "source_url": url, "match": row,
                                 "replay_url": f"{BGA}/gamereview?table={table_id}"}
                        tables.append(entry)
                        entries[table_id] = entry
                    entry = entries[table_id]
                    if not list_only:
                        fetch_replay(client, output, entry, refresh)
                    print(f"{len(seen)}. {entry['replay_url']}", flush=True)
                if (limit and len(seen) >= limit) or (per_source_limit and len(source_seen) >= per_source_limit):
                    break
            if limit and len(seen) >= limit:
                break
        failures = sum("error" in entry for entry in tables)
        index["complete"] = failures == 0
    finally:
        save_json(index_path, index)
    print(f"{len(tables)} Arena duels, {failures} replay errors. Index: {index_path}")
    return int(failures > 0)


def fetch_replay(client, output, entry, refresh):
    table_id = entry["table_id"]
    path = output / f"{table_id}.json"
    try:
        counts = None if refresh else cached_replay(path, table_id)
        if counts is None:
            packets, events = client.logs(table_id)
            counts = len(packets), events
            identity = {key: entry[key] for key in ("table_id", "source_url", "replay_url", "match")}
            save_json(path, {"version": 1, **identity, "event_count": events, "packets": packets})
        entry.update(file=path.name, packet_count=counts[0], event_count=counts[1])
        entry.pop("error", None)
    except (BgaError, OSError) as error:
        entry["error"] = str(error)
        print(f"Table {table_id}: {error}", file=sys.stderr)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stats-url", action="append", help="BGA game history URL, repeatable")
    parser.add_argument("--username", help="BGA login name (default: BGA_USERNAME or prompt)")
    parser.add_argument("--limit", type=int, default=30, help="maximum unique duels scanned (default: 30, 0: all)")
    parser.add_argument("--per-source-limit", type=int, default=0, help="maximum duels per history (0: all)")
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--append", action="store_true", help="keep entries from an existing download index")
    parser.add_argument("--list-only", action="store_true", help="write the index without fetching replay packets")
    parser.add_argument("--refresh", action="store_true", help="re-fetch saved replay files")
    args = parser.parse_args()
    if args.limit < 0 or args.per_source_limit < 0:
        parser.error("Replay limits must be nonnegative.")
    if args.append and args.list_only:
        parser.error("--append requires replay downloads.")
    try:
        sources = [(url, history_source(url)) for url in args.stats_url or [DEFAULT_STATS_URL]]
    except ValueError as error:
        parser.error(str(error))
    try:
        username = args.username or os.environ.get("BGA_USERNAME") or input("BGA username: ").strip()
        if not username:
            raise BgaError("A BGA username is required.")
        password = os.environ.get("BGA_PASSWORD")
        if password is None:
            if not sys.stdin.isatty():
                raise BgaError("Use an interactive terminal or provide BGA_PASSWORD in the environment.")
            password = getpass.getpass("BGA password: ")
        if not password:
            raise BgaError("A BGA password is required.")
        client = BgaClient()
        print("Signing in to BGA.", flush=True)
        client.login(username, password)
        del password
        return collect(client, sources, args.output, args.limit, args.list_only, args.refresh,
                       append=args.append, per_source_limit=args.per_source_limit)
    except (BgaError, OSError, ValueError, EOFError) as error:
        print(f"BGA replay download: {error}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.exit(main())
