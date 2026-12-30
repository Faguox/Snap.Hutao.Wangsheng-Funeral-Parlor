#!/usr/bin/env python3
"""
Incremental updater for bundled WishMetadata_CHS.zip and WishMetadata_EN.zip.

Data sources (zero third-party metadata servers, zero login cookies):
  1. Official MiHoYo Calculator API (CN): avatars & 3-5 star weapons
  2. Official Genshin Impact Announcement API (CN & EN): active wish banners,
     exact start/end timestamps, 5-star & 4-star UP lists, and official banner URLs
  3. Optional UIGF EN dictionary (api.uigf.org/dict/genshin/en.json) + EN announcements
     for English item names of newly released avatars/weapons

Strict append-only policy:
  - Existing historical entries in Avatar.json, Weapon.json, GachaEvent.json, and
    ProfilePicture.json are never deleted or overwritten.
  - Every mutated archive must pass schema, uniqueness, monotonic-count, icon-key,
    and cross-reference invariants before replacing the committed zip files.
"""

from __future__ import annotations

import argparse
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
import html
from html.parser import HTMLParser
import json
from pathlib import Path
import re
import shutil
import sys
import tempfile
from typing import Any
import urllib.error
import urllib.request
import zipfile

CST = timezone(timedelta(hours=8))

CN_AVATAR_LIST_URL = "https://api-takumi.mihoyo.com/event/e20200928calculate/v1/avatar/list"
CN_WEAPON_LIST_URL = "https://api-takumi.mihoyo.com/event/e20200928calculate/v1/weapon/list"
CN_ANN_LIST_URL = (
    "https://hk4e-api.mihoyo.com/common/hk4e_cn/announcement/api/getAnnList"
    "?game=hk4e&game_biz=hk4e_cn&lang=zh-cn&bundle_id=hk4e_cn&platform=pc"
    "&region=cn_gf01&level=55&uid=100000000"
)
CN_ANN_CONTENT_URL = (
    "https://hk4e-api.mihoyo.com/common/hk4e_cn/announcement/api/getAnnContent"
    "?game=hk4e&game_biz=hk4e_cn&lang=zh-cn&bundle_id=hk4e_cn&platform=pc"
    "&region=cn_gf01&level=55&uid=100000000"
)
EN_ANN_LIST_URL = (
    "https://sg-hk4e-api.hoyoverse.com/common/hk4e_global/announcement/api/getAnnList"
    "?game=hk4e&game_biz=hk4e_global&lang=en&bundle_id=hk4e_global&platform=pc"
    "&region=os_usa&level=55&uid=600000000"
)
EN_ANN_CONTENT_URL = (
    "https://sg-hk4e-api.hoyoverse.com/common/hk4e_global/announcement/api/getAnnContent"
    "?game=hk4e&game_biz=hk4e_global&lang=en&bundle_id=hk4e_global&platform=pc"
    "&region=os_usa&level=55&uid=600000000"
)
UIGF_EN_DICT_URL = "https://api.uigf.org/dict/genshin/en.json"

# PlayerBoy, PlayerGirl, MannequinBoy, MannequinGirl — injected separately by AvatarIds.WithPlayers.
MASTER_AVATAR_IDS = frozenset({10000005, 10000007, 10000117, 10000118})

VALID_WEAPON_TYPES = frozenset({1, 10, 11, 12, 13})
VALID_GACHA_TYPES = frozenset({301, 302, 400, 500})
ICON_KEY_RE = re.compile(r"^[A-Za-z0-9_-]+$")
TIME_TAG_RE = re.compile(r"<t[^>]*>\s*(\d{4}/\d{2}/\d{2}\s+\d{2}:\d{2}(?::\d{2})?)\s*</t>")
CN_PLAIN_TIME_RE = re.compile(r"(\d{4}/\d{2}/\d{2}\s+\d{2}:\d{2}(?::\d{2})?)")

ELEMENT_VISION_CHS = {
    1: "火",
    2: "风",
    3: "岩",
    4: "草",
    5: "雷",
    6: "水",
    7: "冰",
}

ELEMENT_VISION_EN = {
    1: "Pyro",
    2: "Anemo",
    3: "Geo",
    4: "Dendro",
    5: "Electro",
    6: "Hydro",
    7: "Cryo",
}

CN_WEAPON_PREFIXES = ("单手剑", "双手剑", "长柄武器", "法器", "弓")
REQUIRED_ARCHIVE_ENTRIES = ("Avatar.json", "Weapon.json", "GachaEvent.json", "ProfilePicture.json")


class MetadataValidationError(RuntimeError):
    """Raised when fetched or merged metadata violates schema or integrity invariants."""


class _TableExtractor(HTMLParser):
    """Extracts <table> rows and cells (preserving raw inner markup for <t> tags and clean text)."""

    def __init__(self) -> None:
        super().__init__(convert_charrefs=False)
        self.tables: list[list[list[str]]] = []
        self._in_table = 0
        self._current_table: list[list[str]] = []
        self._current_row: list[str] | None = None
        self._cell_buf: list[str] | None = None

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        t = tag.lower()
        if t == "table":
            self._in_table += 1
            if self._in_table == 1:
                self._current_table = []
        elif self._in_table == 1 and t == "tr":
            self._current_row = []
        elif self._in_table == 1 and self._current_row is not None and t in ("td", "th"):
            self._cell_buf = []
        elif self._cell_buf is not None:
            if t == "t":
                attr_str = "".join(f' {k}="{v}"' if v is not None else f" {k}" for k, v in attrs)
                self._cell_buf.append(f"<t{attr_str}>")
            elif t in ("br", "p", "div"):
                self._cell_buf.append("\n")

    def handle_endtag(self, tag: str) -> None:
        t = tag.lower()
        if t == "table" and self._in_table > 0:
            if self._in_table == 1:
                self.tables.append(self._current_table)
                self._current_table = []
            self._in_table -= 1
        elif self._in_table == 1 and t == "tr" and self._current_row is not None:
            if any(cell.strip() for cell in self._current_row):
                self._current_table.append(self._current_row)
            self._current_row = None
        elif self._in_table == 1 and self._cell_buf is not None and t in ("td", "th"):
            raw = html.unescape("".join(self._cell_buf)).strip()
            self._current_row.append(raw)
            self._cell_buf = None
        elif self._cell_buf is not None and t == "t":
            self._cell_buf.append("</t>")

    def handle_data(self, data: str) -> None:
        if self._cell_buf is not None:
            self._cell_buf.append(data)

    def handle_entityref(self, name: str) -> None:
        if self._cell_buf is not None:
            self._cell_buf.append(f"&{name};")

    def handle_charref(self, name: str) -> None:
        if self._cell_buf is not None:
            self._cell_buf.append(f"&#{name};")


@dataclass
class UpdateSummary:
    added_avatars: list[dict[str, Any]] = field(default_factory=list)
    added_weapons: list[dict[str, Any]] = field(default_factory=list)
    added_events: list[dict[str, Any]] = field(default_factory=list)
    updated_en_names: list[dict[str, Any]] = field(default_factory=list)
    skipped_announcements: list[str] = field(default_factory=list)

    @property
    def changed(self) -> bool:
        return bool(
            self.added_avatars
            or self.added_weapons
            or self.added_events
            or self.updated_en_names
        )

    def to_dict(self) -> dict[str, Any]:
        return {
            "changed": self.changed,
            "added_avatars": self.added_avatars,
            "added_weapons": self.added_weapons,
            "added_events": self.added_events,
            "updated_en_names": self.updated_en_names,
            "skipped_announcements": self.skipped_announcements,
        }

    def to_markdown(self) -> str:
        lines: list[str] = []
        if not self.changed:
            lines.append("No new avatars, weapons, or wish banners detected.")
            return "\n".join(lines)

        lines.append("### 离线祈愿元数据自动更新 / Automated Wish Metadata Update")
        lines.append("")
        if self.added_avatars:
            lines.append(f"- **新增角色 ({len(self.added_avatars)})**：")
            for a in self.added_avatars:
                lines.append(f"  - `{a['id']}` {a['name_chs']} / {a['name_en']} ({a['quality']}★)")
        if self.added_weapons:
            lines.append(f"- **新增武器 ({len(self.added_weapons)})**：")
            for w in self.added_weapons:
                lines.append(f"  - `{w['id']}` {w['name_chs']} / {w['name_en']} ({w['rank_level']}★)")
        if self.added_events:
            lines.append(f"- **新增祈愿卡池 ({len(self.added_events)})**：")
            for e in self.added_events:
                up5 = ", ".join(e["up5_names"])
                lines.append(
                    f"  - `v{e['version']}` [{e['type']}] **{e['name_chs']}** / {e['name_en']} "
                    f"(`{e['from']}` ~ `{e['to']}`) — UP 5★: {up5}"
                )
        if self.updated_en_names:
            lines.append(f"- **补全英文译名 ({len(self.updated_en_names)})**：")
            for u in self.updated_en_names:
                lines.append(f"  - `{u['id']}` {u['old']} → {u['new']}")
        return "\n".join(lines)


def _http_get_json(url: str, timeout: int = 25) -> dict[str, Any]:
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8"))


def _http_post_json(url: str, payload: dict[str, Any], referer: str, timeout: int = 25) -> dict[str, Any]:
    req = urllib.request.Request(
        url,
        data=json.dumps(payload).encode("utf-8"),
        headers={
            "Content-Type": "application/json",
            "Referer": referer,
            "Origin": referer.rstrip("/"),
            "User-Agent": "Mozilla/5.0",
        },
    )
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8"))


def fetch_cn_official_avatars() -> list[dict[str, Any]]:
    results: list[dict[str, Any]] = []
    seen_ids: set[int] = set()
    for page in range(1, 20):
        resp = _http_post_json(
            CN_AVATAR_LIST_URL,
            {"page": page, "size": 200, "is_all": True},
            referer="https://webstatic.mihoyo.com/",
        )
        if resp.get("retcode") != 0:
            raise MetadataValidationError(f"CN avatar list API failed: retcode={resp.get('retcode')}")
        items = (resp.get("data") or {}).get("list") or []
        if not items:
            break
        added = 0
        for item in items:
            aid = int(item["id"])
            if aid not in seen_ids:
                seen_ids.add(aid)
                results.append(item)
                added += 1
        if added == 0 or len(items) < 200:
            break
    if len(results) < 100:
        raise MetadataValidationError(f"CN avatar list unexpectedly small: {len(results)}")
    return results


def fetch_cn_official_weapons() -> list[dict[str, Any]]:
    results: list[dict[str, Any]] = []
    seen_ids: set[int] = set()
    for page in range(1, 20):
        resp = _http_post_json(
            CN_WEAPON_LIST_URL,
            {"page": page, "size": 200, "weapon_levels": [3, 4, 5]},
            referer="https://webstatic.mihoyo.com/",
        )
        if resp.get("retcode") != 0:
            raise MetadataValidationError(f"CN weapon list API failed: retcode={resp.get('retcode')}")
        items = (resp.get("data") or {}).get("list") or []
        if not items:
            break
        added = 0
        for item in items:
            wid = int(item["id"])
            if wid not in seen_ids:
                seen_ids.add(wid)
                results.append(item)
                added += 1
        if added == 0 or len(items) < 200:
            break
    if len(results) < 200:
        raise MetadataValidationError(f"CN weapon list unexpectedly small: {len(results)}")
    return results


def fetch_announcements(list_url: str, content_url: str) -> tuple[list[dict[str, Any]], dict[int, dict[str, Any]]]:
    list_resp = _http_get_json(list_url)
    content_resp = _http_get_json(content_url)
    if list_resp.get("retcode") != 0 or content_resp.get("retcode") != 0:
        raise MetadataValidationError(
            f"Announcement API failed ({list_url}): list={list_resp.get('retcode')} content={content_resp.get('retcode')}"
        )
    announcements: list[dict[str, Any]] = []
    for group in (list_resp.get("data") or {}).get("list") or []:
        for ann in group.get("list") or []:
            announcements.append(ann)
    content_map: dict[int, dict[str, Any]] = {
        int(item["ann_id"]): item for item in (content_resp.get("data") or {}).get("list") or []
    }
    return announcements, content_map


def fetch_uigf_en_id_to_name() -> dict[int, str]:
    try:
        raw = _http_get_json(UIGF_EN_DICT_URL, timeout=15)
        if not isinstance(raw, dict):
            return {}
        id_to_name: dict[int, str] = {}
        for name, item_id in raw.items():
            if isinstance(name, str) and isinstance(item_id, int) and name.strip():
                id_to_name.setdefault(item_id, name.strip())
        return id_to_name
    except (urllib.error.URLError, TimeoutError, ValueError, OSError):
        return {}


def parse_cst_timestamp(raw: str) -> datetime:
    cleaned = raw.strip().replace("/", "-")
    for fmt in ("%Y-%m-%d %H:%M:%S", "%Y-%m-%d %H:%M"):
        try:
            return datetime.strptime(cleaned, fmt).replace(tzinfo=CST)
        except ValueError:
            continue
    raise MetadataValidationError(f"Unparseable timestamp: {raw!r}")


def format_cst_iso(dt: datetime) -> str:
    return dt.astimezone(CST).strftime("%Y-%m-%dT%H:%M:%S+08:00")


def parse_iso_datetime(raw: str) -> datetime:
    dt = datetime.fromisoformat(raw)
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=CST)
    return dt.astimezone(CST)


def strip_html_text(raw_html: str) -> str:
    text = re.sub(r"<[^>]+>", " ", raw_html)
    return html.unescape(re.sub(r"\s+", " ", text)).strip()


def extract_version_info(
    cn_announcements: list[dict[str, Any]],
    cn_content_map: dict[int, dict[str, Any]],
) -> tuple[str | None, datetime | None]:
    """Extracts the active game version string (e.g. '7.3') and its maintenance start time."""
    for ann in cn_announcements:
        title = ann.get("title", "")
        m = re.search(r"(\d+\.\d+)版本(?:更新说明|维护)", title)
        if not m:
            continue
        version = m.group(1)
        body = (cn_content_map.get(int(ann["ann_id"])) or {}).get("content", "")
        # Look for update/compensation cutoff timestamp (matches exact patch open time 06:00).
        t_match = TIME_TAG_RE.search(body)
        if t_match:
            return version, parse_cst_timestamp(t_match.group(1))
        plain_match = CN_PLAIN_TIME_RE.search(strip_html_text(body))
        if plain_match:
            return version, parse_cst_timestamp(plain_match.group(1))
        if ann.get("start_time"):
            return version, parse_cst_timestamp(ann["start_time"])
        return version, None
    return None, None


def extract_en_banner_name(en_title: str, fallback: str) -> str:
    # Example: Event Wish "Darkest Night Turns to Dawn" - Boosted Drop Rate for ...
    m = re.search(r'(?:Event Wish|Chronicled Wish)\s+"([^"]+)"', en_title)
    if m:
        return m.group(1).strip()
    m2 = re.search(r'"([^"]+)"', en_title)
    if m2:
        return m2.group(1).strip()
    return fallback


def extract_en_names_from_wish_body(en_body: str, is_weapon: bool) -> tuple[list[str], list[str]]:
    """Extracts ordered 5-star and 4-star English names from an EN wish announcement table."""
    extractor = _TableExtractor()
    extractor.feed(en_body)
    if not extractor.tables:
        return [], []
    table = extractor.tables[0]
    up5_cells: list[str] = []
    up4_cells: list[str] = []
    for row in table[1:]:
        if len(row) >= 3:
            up5_cells.append(row[1])
            up4_cells.append(row[2])
        elif len(row) == 2:
            up4_cells.append(row[1])
        elif len(row) == 1:
            up4_cells.append(row[0])

    def _clean(cells: list[str]) -> list[str]:
        names: list[str] = []
        for cell in cells:
            text = re.sub(r"<[^>]+>", "", cell)
            for line in text.splitlines():
                line = line.strip()
                if not line:
                    continue
                if is_weapon:
                    # e.g. Silverdawn (Bow)
                    m = re.match(r'^(.+?)\s*\((?:Sword|Claymore|Polearm|Catalyst|Bow)\)\s*$', line)
                    if m:
                        names.append(m.group(1).strip())
                else:
                    # e.g. "Frostcrown Revival" Anastasya (Cryo)
                    m = re.match(r'^"[^"]+"\s+(.+?)\s*\([^)]+\)\s*$', line)
                    if m:
                        names.append(m.group(1).strip())
        return names

    return _clean(up5_cells), _clean(up4_cells)


def _extract_cn_bracketed_names(text: str, is_weapon: bool) -> list[str]:
    clean = re.sub(r"<[^>]+>", "", text)
    results: list[str] = []
    for token in re.findall(r"「([^」]+)」", clean):
        token = token.strip()
        if not token:
            continue
        if is_weapon:
            if "·" in token:
                prefix, name = token.split("·", 1)
                if prefix in CN_WEAPON_PREFIXES:
                    results.append(name.strip())
        else:
            if "·" in token:
                _, rest = token.split("·", 1)
                name = re.sub(r"[（(][^）)]+[）)]$", "", rest).strip()
                if name:
                    results.append(name)
    return results


def parse_wish_announcement(
    cn_ann: dict[str, Any],
    cn_body: str,
    en_ann: dict[str, Any] | None,
    en_body: str | None,
    active_version: str | None,
    active_version_start: datetime | None,
    cn_avatar_name_to_entry: dict[str, dict[str, Any]],
    cn_weapon_name_to_entry: dict[str, dict[str, Any]],
    existing_events: list[dict[str, Any]],
) -> tuple[dict[str, Any], dict[str, Any], dict[int, str]] | None:
    """
    Parses one official wish announcement into (chs_event, en_event, en_name_hints).
    Returns None if the announcement is not a wish banner event.
    """
    title = (cn_ann.get("title") or "").strip()
    m_title = re.match(r"^「([^」]+)」(?:祈愿|集录祈愿)[：:]", title)
    if not m_title:
        return None
    if "〓祈愿介绍〓" not in cn_body:
        return None

    banner_name_chs = m_title.group(1).strip()
    plain_body = strip_html_text(cn_body)

    # Determine exact GachaType
    if "本祈愿属于「角色活动祈愿-2」" in plain_body:
        gacha_type = 400
    elif "本祈愿属于「角色活动祈愿」" in plain_body:
        gacha_type = 301
    elif banner_name_chs == "神铸赋形" or "「神铸赋形」活动祈愿" in plain_body or "概率提升武器（5星）" in plain_body:
        gacha_type = 302
    elif "本祈愿属于「集录祈愿」" in plain_body or "集录祈愿" in title:
        gacha_type = 500
    else:
        return None

    # Parse structured wish details table
    extractor = _TableExtractor()
    extractor.feed(cn_body)
    if not extractor.tables or len(extractor.tables[0]) < 2:
        raise MetadataValidationError(f"Wish announcement {cn_ann.get('ann_id')} missing details table")

    table = extractor.tables[0]
    duration_cell = table[1][0] if table[1] else ""
    up5_cells: list[str] = []
    up4_cells: list[str] = []
    for row in table[1:]:
        if len(row) >= 3:
            up5_cells.append(row[1])
            up4_cells.append(row[2])
        elif len(row) == 2:
            # Merged rowspan rows put subsequent 4-star items in the remaining column(s).
            up4_cells.append(row[1])
        elif len(row) == 1:
            up4_cells.append(row[0])

    # Extract Version, From, To, Order
    time_tags = TIME_TAG_RE.findall(duration_cell)
    if not time_tags:
        time_tags = CN_PLAIN_TIME_RE.findall(re.sub(r"<[^>]+>", " ", duration_cell))

    ver_in_cell = re.search(r"(\d+\.\d+)版本更新后", duration_cell)
    if ver_in_cell:
        version = ver_in_cell.group(1)
        order = 1
        if not time_tags:
            raise MetadataValidationError(f"Wish announcement {cn_ann.get('ann_id')} missing end timestamp")
        to_dt = parse_cst_timestamp(time_tags[-1])
        if active_version == version and active_version_start is not None:
            from_dt = active_version_start
        else:
            # Fallback to announcement publish time only if version notice is no longer live.
            from_dt = parse_cst_timestamp(cn_ann["start_time"])
    else:
        if len(time_tags) < 2:
            raise MetadataValidationError(f"Wish announcement {cn_ann.get('ann_id')} missing start/end timestamps")
        from_dt = parse_cst_timestamp(time_tags[0])
        to_dt = parse_cst_timestamp(time_tags[1])
        version = active_version or (existing_events[-1]["Version"] if existing_events else "1.0")
        # Compute phase order dynamically from distinct earlier periods in the same version & gacha_type.
        earlier_starts = {
            e["From"]
            for e in existing_events
            if e.get("Version") == version
            and e.get("Type") == gacha_type
            and parse_iso_datetime(e["From"]) < from_dt - timedelta(hours=24)
        }
        order = len(earlier_starts) + 1
        if order < 2:
            order = 2

    if from_dt >= to_dt:
        raise MetadataValidationError(
            f"Wish announcement {cn_ann.get('ann_id')} invalid time window: {from_dt} >= {to_dt}"
        )

    # Extract 5-star and 4-star UP IDs
    up5_ids: list[int] = []
    up4_ids: list[int] = []
    en_name_hints: dict[int, str] = {}

    if gacha_type in (301, 400):
        up5_names = _extract_cn_bracketed_names("\n".join(up5_cells), is_weapon=False)
        up4_names = _extract_cn_bracketed_names("\n".join(up4_cells), is_weapon=False)
        for name in up5_names:
            entry = cn_avatar_name_to_entry.get(name)
            if entry is None:
                raise MetadataValidationError(f"Unknown 5-star avatar {name!r} in wish {cn_ann.get('ann_id')}")
            if entry["Quality"] != 5:
                raise MetadataValidationError(f"Avatar {name!r} is not 5-star in wish {cn_ann.get('ann_id')}")
            if entry["Id"] not in up5_ids:
                up5_ids.append(entry["Id"])
        for name in up4_names:
            entry = cn_avatar_name_to_entry.get(name)
            if entry is None:
                raise MetadataValidationError(f"Unknown 4-star avatar {name!r} in wish {cn_ann.get('ann_id')}")
            if entry["Quality"] != 4:
                raise MetadataValidationError(f"Avatar {name!r} is not 4-star in wish {cn_ann.get('ann_id')}")
            if entry["Id"] not in up4_ids:
                up4_ids.append(entry["Id"])
        if len(up5_ids) < 1 or len(up4_ids) < 1:
            raise MetadataValidationError(f"Incomplete UP list in avatar wish {cn_ann.get('ann_id')}")
        if en_body:
            en_up5, en_up4 = extract_en_names_from_wish_body(en_body, is_weapon=False)
            if len(en_up5) == len(up5_ids):
                en_name_hints.update(zip(up5_ids, en_up5))
            if len(en_up4) == len(up4_ids):
                en_name_hints.update(zip(up4_ids, en_up4))

    elif gacha_type == 302:
        up5_names = _extract_cn_bracketed_names("\n".join(up5_cells), is_weapon=True)
        up4_names = _extract_cn_bracketed_names("\n".join(up4_cells), is_weapon=True)
        for name in up5_names:
            entry = cn_weapon_name_to_entry.get(name)
            if entry is None:
                raise MetadataValidationError(f"Unknown 5-star weapon {name!r} in wish {cn_ann.get('ann_id')}")
            if entry["RankLevel"] != 5:
                raise MetadataValidationError(f"Weapon {name!r} is not 5-star in wish {cn_ann.get('ann_id')}")
            if entry["Id"] not in up5_ids:
                up5_ids.append(entry["Id"])
        for name in up4_names:
            entry = cn_weapon_name_to_entry.get(name)
            if entry is None:
                raise MetadataValidationError(f"Unknown 4-star weapon {name!r} in wish {cn_ann.get('ann_id')}")
            if entry["RankLevel"] != 4:
                raise MetadataValidationError(f"Weapon {name!r} is not 4-star in wish {cn_ann.get('ann_id')}")
            if entry["Id"] not in up4_ids:
                up4_ids.append(entry["Id"])
        if len(up5_ids) < 2 or len(up4_ids) < 1:
            raise MetadataValidationError(f"Incomplete UP list in weapon wish {cn_ann.get('ann_id')}")
        if en_body:
            en_up5, en_up4 = extract_en_names_from_wish_body(en_body, is_weapon=True)
            if len(en_up5) == len(up5_ids):
                en_name_hints.update(zip(up5_ids, en_up5))
            if len(en_up4) == len(up4_ids):
                en_name_hints.update(zip(up4_ids, en_up4))

    elif gacha_type == 500:
        for name in _extract_cn_bracketed_names("\n".join(up5_cells), is_weapon=False):
            entry = cn_avatar_name_to_entry.get(name)
            if entry and entry["Quality"] == 5 and entry["Id"] not in up5_ids:
                up5_ids.append(entry["Id"])
        for name in _extract_cn_bracketed_names("\n".join(up5_cells), is_weapon=True):
            entry = cn_weapon_name_to_entry.get(name)
            if entry and entry["RankLevel"] == 5 and entry["Id"] not in up5_ids:
                up5_ids.append(entry["Id"])
        for name in _extract_cn_bracketed_names("\n".join(up4_cells), is_weapon=False):
            entry = cn_avatar_name_to_entry.get(name)
            if entry and entry["Quality"] == 4 and entry["Id"] not in up4_ids:
                up4_ids.append(entry["Id"])
        for name in _extract_cn_bracketed_names("\n".join(up4_cells), is_weapon=True):
            entry = cn_weapon_name_to_entry.get(name)
            if entry and entry["RankLevel"] == 4 and entry["Id"] not in up4_ids:
                up4_ids.append(entry["Id"])
        if len(up5_ids) < 1:
            raise MetadataValidationError(f"Incomplete UP list in chronicled wish {cn_ann.get('ann_id')}")

    cn_banner_url = (cn_ann.get("banner") or "").strip()
    if not cn_banner_url.startswith("https://"):
        raise MetadataValidationError(f"Invalid CN banner URL in wish {cn_ann.get('ann_id')}: {cn_banner_url!r}")

    en_banner_url = ((en_ann or {}).get("banner") or "").strip()
    if not en_banner_url.startswith("https://"):
        en_banner_url = cn_banner_url

    en_name = extract_en_banner_name((en_ann or {}).get("title", ""), fallback=banner_name_chs)

    from_iso = format_cst_iso(from_dt)
    to_iso = format_cst_iso(to_dt)

    chs_event = {
        "Name": banner_name_chs,
        "Version": version,
        "Order": order,
        "Banner": cn_banner_url,
        "Banner2": cn_banner_url,
        "From": from_iso,
        "To": to_iso,
        "Type": gacha_type,
        "UpOrangeList": sorted(up5_ids),
        "UpPurpleList": sorted(up4_ids),
    }
    en_event = {
        "Name": en_name,
        "Version": version,
        "Order": order,
        "Banner": en_banner_url,
        "Banner2": en_banner_url,
        "From": from_iso,
        "To": to_iso,
        "Type": gacha_type,
        "UpOrangeList": sorted(up5_ids),
        "UpPurpleList": sorted(up4_ids),
    }
    return chs_event, en_event, en_name_hints


def event_already_exists(candidate: dict[str, Any], existing_events: list[dict[str, Any]]) -> bool:
    cand_type = candidate["Type"]
    cand_up5 = sorted(candidate["UpOrangeList"])
    cand_from = parse_iso_datetime(candidate["From"])
    cand_to = parse_iso_datetime(candidate["To"])

    for existing in existing_events:
        if existing.get("Type") != cand_type:
            continue
        if sorted(existing.get("UpOrangeList") or []) != cand_up5:
            continue
        ex_from = parse_iso_datetime(existing["From"])
        ex_to = parse_iso_datetime(existing["To"])
        if abs((cand_from - ex_from).total_seconds()) <= 48 * 3600 or abs((cand_to - ex_to).total_seconds()) <= 48 * 3600:
            return True
    return False


def build_avatar_record(
    raw: dict[str, Any],
    *,
    is_en: bool,
    name: str,
    next_sort: int,
    begin_time_iso: str,
) -> dict[str, Any]:
    aid = int(raw["id"])
    elem_id = int(raw["element_attr_id"])
    quality = int(raw["avatar_level"])
    weapon_cat = int(raw["weapon_cat_id"])
    vision = (ELEMENT_VISION_EN if is_en else ELEMENT_VISION_CHS).get(elem_id, "")
    icon = f"UI_AvatarIcon_Id_{aid}"
    return {
        "Id": aid,
        "PromoteId": aid - 10_000_000 if 10_000_000 < aid < 10_001_000 else aid,
        "Sort": next_sort,
        "Body": 0,
        "Icon": icon,
        "SideIcon": icon,
        "Name": name,
        "Description": "",
        "BeginTime": begin_time_iso,
        "Quality": quality,
        "Weapon": weapon_cat,
        "FetterInfo": {
            "Title": "",
            "Detail": "",
            "Association": 0,
            "Native": "",
            "BirthMonth": 0,
            "BirthDay": 0,
            "VisionBefore": vision,
            "VisionOverrideUnlocked": "",
            "ConstellationBefore": "",
            "CvChinese": "",
            "CvJapanese": "",
            "CvEnglish": "",
            "CvKorean": "",
        },
    }


def build_weapon_record(
    raw: dict[str, Any],
    *,
    name: str,
    next_sort: int,
) -> dict[str, Any]:
    wid = int(raw["id"])
    icon = f"UI_EquipIcon_Id_{wid}"
    return {
        "Id": wid,
        "PromoteId": wid,
        "Sort": next_sort,
        "WeaponType": int(raw["weapon_cat_id"]),
        "RankLevel": int(raw["weapon_level"]),
        "Name": name,
        "Description": "",
        "Icon": icon,
        "AwakenIcon": icon,
    }


def read_metadata_zip(zip_path: Path) -> dict[str, list[dict[str, Any]]]:
    with zipfile.ZipFile(zip_path, "r") as zf:
        names = set(zf.namelist())
        missing = [entry for entry in REQUIRED_ARCHIVE_ENTRIES if entry not in names]
        if missing:
            raise MetadataValidationError(f"{zip_path.name} missing required entries: {missing}")
        return {entry: json.loads(zf.read(entry).decode("utf-8")) for entry in REQUIRED_ARCHIVE_ENTRIES}


def write_metadata_zip_atomic(zip_path: Path, data: dict[str, list[dict[str, Any]]]) -> None:
    fd, tmp_name = tempfile.mkstemp(prefix=f".{zip_path.stem}.", suffix=".zip", dir=str(zip_path.parent))
    tmp_path = Path(tmp_name)
    try:
        with zipfile.ZipFile(tmp_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
            for entry in REQUIRED_ARCHIVE_ENTRIES:
                info = zipfile.ZipInfo(filename=entry, date_time=(2026, 1, 1, 0, 0, 0))
                info.compress_type = zipfile.ZIP_DEFLATED
                payload = json.dumps(data[entry], ensure_ascii=False, separators=(",", ":")).encode("utf-8")
                zf.writestr(info, payload)
        shutil.move(str(tmp_path), str(zip_path))
    except Exception:
        if tmp_path.exists():
            tmp_path.unlink(missing_ok=True)
        raise
    finally:
        try:
            import os
            os.close(fd)
        except OSError:
            pass


def validate_merged_archives(
    prev_chs: dict[str, list[dict[str, Any]]],
    prev_en: dict[str, list[dict[str, Any]]],
    next_chs: dict[str, list[dict[str, Any]]],
    next_en: dict[str, list[dict[str, Any]]],
) -> None:
    for label, prev, curr in (("CHS", prev_chs, next_chs), ("EN", prev_en, next_en)):
        for entry in REQUIRED_ARCHIVE_ENTRIES:
            if len(curr[entry]) < len(prev[entry]):
                raise MetadataValidationError(
                    f"{label} {entry} shrunk from {len(prev[entry])} to {len(curr[entry])}"
                )

        avatar_ids: set[int] = set()
        avatar_names: set[str] = set()
        for a in curr["Avatar.json"]:
            aid = int(a["Id"])
            if aid in MASTER_AVATAR_IDS:
                raise MetadataValidationError(f"{label} Avatar.json contains master avatar {aid}")
            if aid in avatar_ids:
                raise MetadataValidationError(f"{label} Avatar.json duplicate Id {aid}")
            name = (a.get("Name") or "").strip()
            if not name:
                raise MetadataValidationError(f"{label} Avatar.json empty Name for {aid}")
            if name in avatar_names:
                raise MetadataValidationError(f"{label} Avatar.json duplicate Name {name!r}")
            if int(a["Quality"]) not in (4, 5, 105):
                raise MetadataValidationError(f"{label} Avatar.json invalid Quality for {aid}: {a['Quality']}")
            if not ICON_KEY_RE.match(a.get("Icon") or ""):
                raise MetadataValidationError(f"{label} Avatar.json invalid Icon key for {aid}: {a.get('Icon')!r}")
            avatar_ids.add(aid)
            avatar_names.add(name)

        weapon_ids: set[int] = set()
        weapon_names: set[str] = set()
        for w in curr["Weapon.json"]:
            wid = int(w["Id"])
            if wid in weapon_ids:
                raise MetadataValidationError(f"{label} Weapon.json duplicate Id {wid}")
            name = (w.get("Name") or "").strip()
            if not name:
                raise MetadataValidationError(f"{label} Weapon.json empty Name for {wid}")
            if name in weapon_names:
                raise MetadataValidationError(f"{label} Weapon.json duplicate Name {name!r}")
            if int(w["RankLevel"]) not in (1, 2, 3, 4, 5):
                raise MetadataValidationError(f"{label} Weapon.json invalid RankLevel for {wid}")
            if not ICON_KEY_RE.match(w.get("Icon") or ""):
                raise MetadataValidationError(f"{label} Weapon.json invalid Icon key for {wid}: {w.get('Icon')!r}")
            weapon_ids.add(wid)
            weapon_names.add(name)

        known_item_ids = avatar_ids | weapon_ids
        for idx, ev in enumerate(curr["GachaEvent.json"]):
            if ev.get("Type") not in VALID_GACHA_TYPES:
                raise MetadataValidationError(f"{label} GachaEvent[{idx}] invalid Type {ev.get('Type')}")
            if not (ev.get("Name") or "").strip():
                raise MetadataValidationError(f"{label} GachaEvent[{idx}] empty Name")
            if not (ev.get("Banner") or "").startswith("https://"):
                raise MetadataValidationError(f"{label} GachaEvent[{idx}] invalid Banner URL")
            from_dt = parse_iso_datetime(ev["From"])
            to_dt = parse_iso_datetime(ev["To"])
            if from_dt >= to_dt:
                raise MetadataValidationError(f"{label} GachaEvent[{idx}] From >= To")
            up5 = ev.get("UpOrangeList") or []
            if not up5:
                raise MetadataValidationError(f"{label} GachaEvent[{idx}] empty UpOrangeList")
            for item_id in up5:
                if int(item_id) not in known_item_ids:
                    raise MetadataValidationError(f"{label} GachaEvent[{idx}] unknown UpOrangeList ID {item_id}")
            for item_id in ev.get("UpPurpleList") or []:
                if int(item_id) not in known_item_ids:
                    raise MetadataValidationError(f"{label} GachaEvent[{idx}] unknown UpPurpleList ID {item_id}")

    # Cross-locale parity invariants
    chs_av_ids = {int(a["Id"]) for a in next_chs["Avatar.json"]}
    en_av_ids = {int(a["Id"]) for a in next_en["Avatar.json"]}
    if chs_av_ids != en_av_ids:
        raise MetadataValidationError(f"CHS/EN Avatar ID mismatch: diff={chs_av_ids ^ en_av_ids}")

    if len(next_chs["GachaEvent.json"]) != len(next_en["GachaEvent.json"]):
        raise MetadataValidationError(
            f"CHS/EN GachaEvent count mismatch: {len(next_chs['GachaEvent.json'])} vs {len(next_en['GachaEvent.json'])}"
        )


def merge_official_updates(
    chs_data: dict[str, list[dict[str, Any]]],
    en_data: dict[str, list[dict[str, Any]]],
    *,
    cn_avatars: list[dict[str, Any]],
    cn_weapons: list[dict[str, Any]],
    cn_announcements: list[dict[str, Any]],
    cn_content_map: dict[int, dict[str, Any]],
    en_announcements: list[dict[str, Any]],
    en_content_map: dict[int, dict[str, Any]],
    uigf_en_names: dict[int, str],
    now_cst: datetime | None = None,
) -> tuple[dict[str, list[dict[str, Any]]], dict[str, list[dict[str, Any]]], UpdateSummary]:
    now = (now_cst or datetime.now(CST)).astimezone(CST)
    begin_time_iso = now.replace(hour=0, minute=0, second=0, microsecond=0).strftime("%Y-%m-%dT%H:%M:%S+08:00")

    next_chs = {k: [dict(item) for item in v] for k, v in chs_data.items()}
    next_en = {k: [dict(item) for item in v] for k, v in en_data.items()}
    summary = UpdateSummary()

    # 1. Merge new Avatars
    chs_av_ids = {int(a["Id"]) for a in next_chs["Avatar.json"]}
    chs_av_names = {a["Name"] for a in next_chs["Avatar.json"]}
    en_av_ids = {int(a["Id"]) for a in next_en["Avatar.json"]}
    en_av_names = {a["Name"] for a in next_en["Avatar.json"]}
    max_chs_av_sort = max((int(a.get("Sort", 0)) for a in next_chs["Avatar.json"]), default=0)
    max_en_av_sort = max((int(a.get("Sort", 0)) for a in next_en["Avatar.json"]), default=0)

    for raw in sorted(cn_avatars, key=lambda x: int(x["id"])):
        aid = int(raw["id"])
        name_chs = (raw.get("name") or "").strip()
        quality = int(raw.get("avatar_level") or 0)
        weapon_cat = int(raw.get("weapon_cat_id") or 0)
        elem_id = int(raw.get("element_attr_id") or 0)
        if (
            aid in MASTER_AVATAR_IDS
            or aid < 10_000_000
            or aid > 99_999_999
            or quality not in (4, 5)
            or weapon_cat not in VALID_WEAPON_TYPES
            or elem_id not in ELEMENT_VISION_CHS
            or not name_chs
        ):
            continue

        added_here = False
        name_en = uigf_en_names.get(aid, name_chs)
        if aid not in chs_av_ids and name_chs not in chs_av_names:
            max_chs_av_sort += 1
            next_chs["Avatar.json"].append(
                build_avatar_record(raw, is_en=False, name=name_chs, next_sort=max_chs_av_sort, begin_time_iso=begin_time_iso)
            )
            chs_av_ids.add(aid)
            chs_av_names.add(name_chs)
            added_here = True

        if aid not in en_av_ids:
            final_en_name = name_en if name_en not in en_av_names else f"{name_en} ({aid})"
            max_en_av_sort += 1
            next_en["Avatar.json"].append(
                build_avatar_record(raw, is_en=True, name=final_en_name, next_sort=max_en_av_sort, begin_time_iso=begin_time_iso)
            )
            en_av_ids.add(aid)
            en_av_names.add(final_en_name)
            added_here = True

        if added_here:
            summary.added_avatars.append({"id": aid, "name_chs": name_chs, "name_en": name_en, "quality": quality})

    # 2. Merge new Weapons (3-5 star)
    chs_wp_ids = {int(w["Id"]) for w in next_chs["Weapon.json"]}
    chs_wp_names = {w["Name"] for w in next_chs["Weapon.json"]}
    en_wp_ids = {int(w["Id"]) for w in next_en["Weapon.json"]}
    en_wp_names = {w["Name"] for w in next_en["Weapon.json"]}
    max_chs_wp_sort = max((int(w.get("Sort", 0)) for w in next_chs["Weapon.json"]), default=0)
    max_en_wp_sort = max((int(w.get("Sort", 0)) for w in next_en["Weapon.json"]), default=0)

    for raw in sorted(cn_weapons, key=lambda x: int(x["id"])):
        wid = int(raw["id"])
        name_chs = (raw.get("name") or "").strip()
        rank_level = int(raw.get("weapon_level") or 0)
        weapon_cat = int(raw.get("weapon_cat_id") or 0)
        if (
            wid < 10_000
            or wid > 99_999
            or rank_level not in (3, 4, 5)
            or weapon_cat not in VALID_WEAPON_TYPES
            or not name_chs
        ):
            continue

        added_here = False
        name_en = uigf_en_names.get(wid, name_chs)
        if wid not in chs_wp_ids and name_chs not in chs_wp_names:
            max_chs_wp_sort += 1
            next_chs["Weapon.json"].append(build_weapon_record(raw, name=name_chs, next_sort=max_chs_wp_sort))
            chs_wp_ids.add(wid)
            chs_wp_names.add(name_chs)
            added_here = True

        if wid not in en_wp_ids:
            final_en_name = name_en if name_en not in en_wp_names else f"{name_en} ({wid})"
            max_en_wp_sort += 1
            next_en["Weapon.json"].append(build_weapon_record(raw, name=final_en_name, next_sort=max_en_wp_sort))
            en_wp_ids.add(wid)
            en_wp_names.add(final_en_name)
            added_here = True

        if added_here:
            summary.added_weapons.append({"id": wid, "name_chs": name_chs, "name_en": name_en, "rank_level": rank_level})

    # 3. Parse and append new GachaEvents from official announcements
    cn_avatar_by_name = {a["Name"]: a for a in next_chs["Avatar.json"]}
    cn_weapon_by_name = {w["Name"]: w for w in next_chs["Weapon.json"]}
    cn_id_to_name = {
        **{int(a["Id"]): a["Name"] for a in next_chs["Avatar.json"]},
        **{int(w["Id"]): w["Name"] for w in next_chs["Weapon.json"]},
    }
    en_ann_by_id = {int(a["ann_id"]): a for a in en_announcements}
    active_version, active_version_start = extract_version_info(cn_announcements, cn_content_map)

    en_name_hints_all: dict[int, str] = {}
    parsed_pairs: list[tuple[dict[str, Any], dict[str, Any]]] = []
    for cn_ann in sorted(cn_announcements, key=lambda x: int(x["ann_id"])):
        ann_id = int(cn_ann["ann_id"])
        cn_body = (cn_content_map.get(ann_id) or {}).get("content", "")
        en_ann = en_ann_by_id.get(ann_id)
        en_body = (en_content_map.get(ann_id) or {}).get("content")
        parsed = parse_wish_announcement(
            cn_ann=cn_ann,
            cn_body=cn_body,
            en_ann=en_ann,
            en_body=en_body,
            active_version=active_version,
            active_version_start=active_version_start,
            cn_avatar_name_to_entry=cn_avatar_by_name,
            cn_weapon_name_to_entry=cn_weapon_by_name,
            existing_events=next_chs["GachaEvent.json"],
        )
        if parsed is None:
            continue
        chs_ev, en_ev, hints = parsed
        en_name_hints_all.update(hints)
        parsed_pairs.append((chs_ev, en_ev))

    # Backfill EN names for synthetic entries if EN announcement or UIGF now provides the official EN name.
    all_en_name_sources = {**uigf_en_names, **en_name_hints_all}
    existing_en_av_names = {a["Name"] for a in next_en["Avatar.json"]}
    for av in next_en["Avatar.json"]:
        aid = int(av["Id"])
        if av.get("Icon", "").startswith("UI_AvatarIcon_Id_") and aid in all_en_name_sources:
            candidate_name = all_en_name_sources[aid]
            if candidate_name and candidate_name != av["Name"] and candidate_name not in existing_en_av_names:
                old_name = av["Name"]
                existing_en_av_names.discard(old_name)
                av["Name"] = candidate_name
                existing_en_av_names.add(candidate_name)
                if not any(a["id"] == aid for a in summary.added_avatars):
                    summary.updated_en_names.append({"id": aid, "old": old_name, "new": candidate_name})
                else:
                    for a in summary.added_avatars:
                        if a["id"] == aid:
                            a["name_en"] = candidate_name

    existing_en_wp_names = {w["Name"] for w in next_en["Weapon.json"]}
    for wp in next_en["Weapon.json"]:
        wid = int(wp["Id"])
        if wp.get("Icon", "").startswith("UI_EquipIcon_Id_") and wid in all_en_name_sources:
            candidate_name = all_en_name_sources[wid]
            if candidate_name and candidate_name != wp["Name"] and candidate_name not in existing_en_wp_names:
                old_name = wp["Name"]
                existing_en_wp_names.discard(old_name)
                wp["Name"] = candidate_name
                existing_en_wp_names.add(candidate_name)
                if not any(w["id"] == wid for w in summary.added_weapons):
                    summary.updated_en_names.append({"id": wid, "old": old_name, "new": candidate_name})
                else:
                    for w in summary.added_weapons:
                        if w["id"] == wid:
                            w["name_en"] = candidate_name

    # Append new GachaEvents in chronological/type order (301 -> 400 -> 302 -> 500)
    type_order = {301: 0, 400: 1, 302: 2, 500: 3}
    parsed_pairs.sort(key=lambda pair: (pair[0]["From"], type_order.get(pair[0]["Type"], 99)))
    for chs_ev, en_ev in parsed_pairs:
        if event_already_exists(chs_ev, next_chs["GachaEvent.json"]):
            continue
        next_chs["GachaEvent.json"].append(chs_ev)
        next_en["GachaEvent.json"].append(en_ev)
        summary.added_events.append(
            {
                "version": chs_ev["Version"],
                "order": chs_ev["Order"],
                "type": chs_ev["Type"],
                "name_chs": chs_ev["Name"],
                "name_en": en_ev["Name"],
                "from": chs_ev["From"],
                "to": chs_ev["To"],
                "up5_ids": chs_ev["UpOrangeList"],
                "up5_names": [cn_id_to_name.get(i, str(i)) for i in chs_ev["UpOrangeList"]],
            }
        )

    validate_merged_archives(chs_data, en_data, next_chs, next_en)
    return next_chs, next_en, summary


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Incrementally update embedded WishMetadata_CHS/EN.zip from official APIs.")
    parser.add_argument(
        "--embedded-dir",
        type=Path,
        default=Path("src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/Metadata/Provider/Embedded"),
        help="Directory containing WishMetadata_CHS.zip and WishMetadata_EN.zip",
    )
    parser.add_argument("--dry-run", action="store_true", help="Fetch and validate without modifying zip files.")
    parser.add_argument("--summary-json", type=Path, default=None, help="Optional path to write machine-readable summary JSON.")
    parser.add_argument("--summary-md", type=Path, default=None, help="Optional path to write Markdown release notes summary.")
    args = parser.parse_args(argv)

    chs_zip = args.embedded_dir / "WishMetadata_CHS.zip"
    en_zip = args.embedded_dir / "WishMetadata_EN.zip"

    prev_chs = read_metadata_zip(chs_zip)
    prev_en = read_metadata_zip(en_zip)

    cn_avatars = fetch_cn_official_avatars()
    cn_weapons = fetch_cn_official_weapons()
    cn_anns, cn_content = fetch_announcements(CN_ANN_LIST_URL, CN_ANN_CONTENT_URL)
    en_anns, en_content = fetch_announcements(EN_ANN_LIST_URL, EN_ANN_CONTENT_URL)
    uigf_en = fetch_uigf_en_id_to_name()

    next_chs, next_en, summary = merge_official_updates(
        prev_chs,
        prev_en,
        cn_avatars=cn_avatars,
        cn_weapons=cn_weapons,
        cn_announcements=cn_anns,
        cn_content_map=cn_content,
        en_announcements=en_anns,
        en_content_map=en_content,
        uigf_en_names=uigf_en,
    )

    if summary.changed and not args.dry_run:
        write_metadata_zip_atomic(chs_zip, next_chs)
        write_metadata_zip_atomic(en_zip, next_en)
        # Re-read written archives to verify zip integrity on disk.
        reloaded_chs = read_metadata_zip(chs_zip)
        reloaded_en = read_metadata_zip(en_zip)
        validate_merged_archives(prev_chs, prev_en, reloaded_chs, reloaded_en)

    if args.summary_json is not None:
        args.summary_json.parent.mkdir(parents=True, exist_ok=True)
        args.summary_json.write_text(json.dumps(summary.to_dict(), ensure_ascii=False, indent=2), encoding="utf-8")

    md = summary.to_markdown()
    if args.summary_md is not None:
        args.summary_md.parent.mkdir(parents=True, exist_ok=True)
        args.summary_md.write_text(md + "\n", encoding="utf-8")

    print(md)
    return 0


if __name__ == "__main__":
    sys.exit(main())
