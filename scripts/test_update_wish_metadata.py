#!/usr/bin/env python3
"""Unit tests for scripts/update_wish_metadata.py."""

from __future__ import annotations

from datetime import datetime
from pathlib import Path
import shutil
import tempfile
import unittest

import update_wish_metadata as updater

EMBEDDED_DIR = Path(__file__).resolve().parent.parent / (
    "src/Snap.Hutao.Remastered/Snap.Hutao.Remastered/Service/Metadata/Provider/Embedded"
)


class UpdateWishMetadataTests(unittest.TestCase):
    def setUp(self) -> None:
        self.base_chs = updater.read_metadata_zip(EMBEDDED_DIR / "WishMetadata_CHS.zip")
        self.base_en = updater.read_metadata_zip(EMBEDDED_DIR / "WishMetadata_EN.zip")

    def test_existing_embedded_archives_pass_all_invariants(self) -> None:
        updater.validate_merged_archives(self.base_chs, self.base_en, self.base_chs, self.base_en)

    def test_phase1_and_new_avatar_weapon_merge_with_en_announcement_names(self) -> None:
        cn_avatars = [
            {
                "id": 10000005,  # Master avatar: MUST be ignored
                "name": "旅行者",
                "avatar_level": 5,
                "weapon_cat_id": 1,
                "element_attr_id": 7,
            },
            {
                "id": 10000199,
                "name": "霜月测试者",
                "avatar_level": 5,
                "weapon_cat_id": 12,
                "element_attr_id": 7,
            },
            {
                "id": 10000200,
                "name": "寒星伴行",
                "avatar_level": 4,
                "weapon_cat_id": 1,
                "element_attr_id": 5,
            },
        ]
        cn_weapons = [
            {
                "id": 15599,
                "name": "测试长弓",
                "weapon_level": 5,
                "weapon_cat_id": 12,
            },
            {
                "id": 12599,
                "name": "测试大剑",
                "weapon_level": 5,
                "weapon_cat_id": 11,
            },
        ]
        cn_announcements = [
            {
                "ann_id": 30000,
                "title": "「霜雪之境」7.4版本更新说明",
                "start_time": "2027-01-27 07:00:00",
                "end_time": "2027-03-10 06:00:00",
                "banner": "https://sdk-webstatic.mihoyo.com/upload/ann/2027/01/27/ver74.jpg",
            },
            {
                "ann_id": 30001,
                "title": "「寒夜极光」祈愿：「雪冠映月·霜月测试者(冰)」概率UP！",
                "start_time": "2027-01-25 12:00:00",
                "end_time": "2027-02-16 17:59:00",
                "banner": "https://sdk-webstatic.mihoyo.com/upload/ann/2027/01/25/av1.jpg",
            },
            {
                "ann_id": 30002,
                "title": "「神铸赋形」祈愿：「弓·测试长弓」「双手剑·测试大剑」概率UP！",
                "start_time": "2027-01-25 12:00:00",
                "end_time": "2027-02-16 17:59:00",
                "banner": "https://sdk-webstatic.mihoyo.com/upload/ann/2027/01/25/wp1.jpg",
            },
            {
                "ann_id": 30099,
                "title": "「无关活动」活动：新手自选邀请「奔行世间」常驻祈愿5星角色",
                "start_time": "2027-01-25 12:00:00",
                "end_time": "2027-07-01 07:00:00",
                "banner": "https://sdk-webstatic.mihoyo.com/upload/ann/2027/01/25/other.jpg",
            },
        ]
        cn_content = {
            30000: {
                "ann_id": 30000,
                "content": '<p>停服更新补偿：<t class="t_gl">2027/01/27 06:00</t> 前冒险等阶达到5级。</p>',
            },
            30001: {
                "ann_id": 30001,
                "content": (
                    "<p>〓祈愿介绍〓</p>"
                    "<table>"
                    "<tr><td>祈愿时间</td><td>概率提升角色（5星）</td><td>概率提升角色（4星）</td></tr>"
                    '<tr><td>7.4版本更新后~<t class="t_lc">2027/02/16 17:59</t></td>'
                    "<td>「雪冠映月·霜月测试者(冰)」</td><td>「雷光疾影·寒星伴行(雷)」</td></tr>"
                    "<tr><td>「绮思晚星·莱依拉(冰)」</td></tr>"
                    "<tr><td>「无害甜度·砂糖(风)」</td></tr>"
                    "</table>"
                    "<p>※ 本祈愿属于「角色活动祈愿」。</p>"
                ),
            },
            30002: {
                "ann_id": 30002,
                "content": (
                    "<p>〓祈愿介绍〓</p>"
                    "<table>"
                    "<tr><td>祈愿时间</td><td>概率提升武器（5星）</td><td>概率提升武器（4星）</td></tr>"
                    '<tr><td>7.4版本更新后~<t class="t_lc">2027/02/16 17:59</t></td>'
                    "<td><p>「弓·测试长弓」</p><p>「双手剑·测试大剑」</p></td>"
                    "<td>「单手剑·匣里龙吟」</td></tr>"
                    "<tr><td>「双手剑·雨裁」</td></tr>"
                    "</table>"
                    "<p>活动期间，旅行者可以在「神铸赋形」活动祈愿中获得更多武器与角色。</p>"
                ),
            },
            30099: {"ann_id": 30099, "content": "<p>普通活动</p>"},
        }
        en_announcements = [
            {
                "ann_id": 30001,
                "title": 'Event Wish "Aurora of Frost" - Boosted Drop Rate for "Lunar Crown" FrostTester (Cryo)!',
                "banner": "https://sdk.hoyoverse.com/upload/ann/2027/01/25/av1_en.jpg",
            },
            {
                "ann_id": 30002,
                "title": 'Event Wish "Epitome Invocation" - Boosted Drop Rate for TestBow (Bow) and TestClaymore (Claymore)!',
                "banner": "https://sdk.hoyoverse.com/upload/ann/2027/01/25/wp1_en.jpg",
            },
        ]
        en_content = {
            30001: {
                "ann_id": 30001,
                "content": (
                    "<table>"
                    "<tr><td>Duration</td><td>5-Star</td><td>4-Star</td></tr>"
                    '<tr><td>After Version 7.4<t class="t_lc">2027/02/16 17:59</t></td>'
                    '<td>"Lunar Crown" FrostTester (Cryo)</td><td>"Spark Runner" StarPal (Electro)</td></tr>'
                    '<tr><td>"Fantastical Evening Star" Layla (Cryo)</td></tr>'
                    '<tr><td>"Harmless Sweetie" Sucrose (Anemo)</td></tr>'
                    "</table>"
                ),
            },
            30002: {
                "ann_id": 30002,
                "content": (
                    "<table>"
                    "<tr><td>Duration</td><td>5-Star</td><td>4-Star</td></tr>"
                    '<tr><td>After Version 7.4<t class="t_lc">2027/02/16 17:59</t></td>'
                    "<td><p>TestBow (Bow)</p><p>TestClaymore (Claymore)</p></td>"
                    "<td>Lion's Roar (Sword)</td></tr>"
                    "<tr><td>Rainslasher (Claymore)</td></tr>"
                    "</table>"
                ),
            },
        }

        next_chs, next_en, summary = updater.merge_official_updates(
            self.base_chs,
            self.base_en,
            cn_avatars=cn_avatars,
            cn_weapons=cn_weapons,
            cn_announcements=cn_announcements,
            cn_content_map=cn_content,
            en_announcements=en_announcements,
            en_content_map=en_content,
            uigf_en_names={},
            now_cst=datetime(2027, 1, 27, 10, 0, tzinfo=updater.CST),
        )

        self.assertTrue(summary.changed)
        self.assertEqual(len(summary.added_avatars), 2)
        self.assertEqual(len(summary.added_weapons), 2)
        self.assertEqual(len(summary.added_events), 2)

        # Verify EN names were resolved from the EN wish announcement HTML automatically
        en_av_map = {a["Id"]: a for a in next_en["Avatar.json"]}
        self.assertEqual(en_av_map[10000199]["Name"], "FrostTester")
        self.assertEqual(en_av_map[10000199]["Icon"], "UI_AvatarIcon_Id_10000199")
        self.assertEqual(en_av_map[10000199]["FetterInfo"]["VisionBefore"], "Cryo")
        self.assertEqual(en_av_map[10000200]["Name"], "StarPal")

        en_wp_map = {w["Id"]: w for w in next_en["Weapon.json"]}
        self.assertEqual(en_wp_map[15599]["Name"], "TestBow")
        self.assertEqual(en_wp_map[15599]["Icon"], "UI_EquipIcon_Id_15599")
        self.assertEqual(en_wp_map[12599]["Name"], "TestClaymore")

        # Verify GachaEvent timestamps, version, order, types, and EN banner mapping
        ev_chs_av = next_chs["GachaEvent.json"][-2]
        ev_en_av = next_en["GachaEvent.json"][-2]
        self.assertEqual(ev_chs_av["Type"], 301)
        self.assertEqual(ev_chs_av["Version"], "7.4")
        self.assertEqual(ev_chs_av["Order"], 1)
        self.assertEqual(ev_chs_av["From"], "2027-01-27T06:00:00+08:00")
        self.assertEqual(ev_chs_av["To"], "2027-02-16T17:59:00+08:00")
        self.assertEqual(ev_chs_av["UpOrangeList"], [10000199])
        self.assertIn(10000200, ev_chs_av["UpPurpleList"])
        self.assertEqual(ev_en_av["Name"], "Aurora of Frost")
        self.assertEqual(ev_en_av["Banner"], "https://sdk.hoyoverse.com/upload/ann/2027/01/25/av1_en.jpg")

        # Running the exact same payload a second time must be a 100% idempotent no-op!
        _, _, summary2 = updater.merge_official_updates(
            next_chs,
            next_en,
            cn_avatars=cn_avatars,
            cn_weapons=cn_weapons,
            cn_announcements=cn_announcements,
            cn_content_map=cn_content,
            en_announcements=en_announcements,
            en_content_map=en_content,
            uigf_en_names={},
            now_cst=datetime(2027, 1, 28, 10, 0, tzinfo=updater.CST),
        )
        self.assertFalse(summary2.changed)

    def test_phase2_banner_computes_order_2_and_explicit_start_end(self) -> None:
        cn_announcements = [
            {
                "ann_id": 31001,
                "title": "「星辰再临」祈愿：「霜冕昭苏·安娜丝塔夏(冰)」概率UP！",
                "start_time": "2027-01-04 12:00:00",
                "end_time": "2027-01-26 14:59:00",
                "banner": "https://sdk-webstatic.mihoyo.com/upload/ann/2027/01/04/p2.jpg",
            }
        ]
        cn_content = {
            31001: {
                "ann_id": 31001,
                "content": (
                    "<p>〓祈愿介绍〓</p>"
                    "<table>"
                    "<tr><td>祈愿时间</td><td>概率提升角色（5星）</td><td>概率提升角色（4星）</td></tr>"
                    '<tr><td><t class="t_lc">2027/01/05 18:00</t>~<t class="t_lc">2027/01/26 14:59</t></td>'
                    "<td>「霜冕昭苏·安娜丝塔夏(冰)」</td><td>「无害甜度·砂糖(风)」</td></tr>"
                    "</table>"
                    "<p>※ 本祈愿属于「角色活动祈愿-2」。</p>"
                ),
            }
        }
        next_chs, next_en, summary = updater.merge_official_updates(
            self.base_chs,
            self.base_en,
            cn_avatars=[],
            cn_weapons=[],
            cn_announcements=cn_announcements,
            cn_content_map=cn_content,
            en_announcements=[],
            en_content_map={},
            uigf_en_names={},
        )
        self.assertTrue(summary.changed)
        self.assertEqual(len(summary.added_events), 1)
        added = next_chs["GachaEvent.json"][-1]
        self.assertEqual(added["Type"], 400)
        self.assertEqual(added["Order"], 2)
        self.assertEqual(added["From"], "2027-01-05T18:00:00+08:00")
        self.assertEqual(added["To"], "2027-01-26T14:59:00+08:00")
        self.assertEqual(len(next_chs["GachaEvent.json"]), len(next_en["GachaEvent.json"]))

    def test_validation_rejects_shrunk_archive_or_master_avatar_or_bad_icon(self) -> None:
        shrunk = {**self.base_chs, "Avatar.json": self.base_chs["Avatar.json"][:-1]}
        with self.assertRaises(updater.MetadataValidationError):
            updater.validate_merged_archives(self.base_chs, self.base_en, shrunk, self.base_en)

        bad_icon = {
            **self.base_chs,
            "Avatar.json": [
                *self.base_chs["Avatar.json"],
                {**self.base_chs["Avatar.json"][-1], "Id": 10000999, "Name": "坏图标", "Icon": "../evil"},
            ],
        }
        with self.assertRaises(updater.MetadataValidationError):
            updater.validate_merged_archives(self.base_chs, self.base_en, bad_icon, self.base_en)

    def test_atomic_zip_roundtrip_preserves_all_entries(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            dst = Path(tmp) / "WishMetadata_CHS.zip"
            shutil.copy2(EMBEDDED_DIR / "WishMetadata_CHS.zip", dst)
            data = updater.read_metadata_zip(dst)
            updater.write_metadata_zip_atomic(dst, data)
            reloaded = updater.read_metadata_zip(dst)
            self.assertEqual(len(reloaded["Avatar.json"]), len(data["Avatar.json"]))
            self.assertEqual(len(reloaded["Weapon.json"]), len(data["Weapon.json"]))
            self.assertEqual(len(reloaded["GachaEvent.json"]), len(data["GachaEvent.json"]))
            self.assertEqual(len(reloaded["ProfilePicture.json"]), len(data["ProfilePicture.json"]))


if __name__ == "__main__":
    unittest.main()
