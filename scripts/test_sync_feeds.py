import subprocess
import unittest
from unittest.mock import patch

import sync_feeds as feeds


def entry(patch_number=11):
    url = f"https://github.com/FirstMelody/SodiumXIV/releases/download/v0.17.{patch_number}/SodiumXIV.zip"
    return {"InternalName": "SodiumXIV", "AssemblyVersion": f"0.17.{patch_number}.0",
            "DownloadLinkInstall": url, "DownloadLinkUpdate": url}


class SyncTests(unittest.TestCase):
    def setUp(self):
        self.api = self.enterContext(patch.object(feeds, "api"))
        self.enterContext(patch.object(feeds.time, "sleep"))

    def test_dispatch_once_and_wait_for_visible_shared_index(self):
        self.api.side_effect = [
            [entry()], {"workflow_run_id": 1}, subprocess.CalledProcessError(1, "gh"),
            {"conclusion": None}, {"conclusion": "success"}, [entry(10)], [entry()],
            {"workflow_run_id": 2}, {"conclusion": "success"}, [entry()],
        ]
        feeds.main()
        calls = self.api.call_args_list
        self.assertEqual([(c.args[0], c.args[1]) for c in calls if "POST" in c.args], [
            ("DalamudPlugins", "actions/workflows/sync.yml/dispatches"),
            ("LithiumXIV", "actions/workflows/sync-feed.yml/dispatches")])
        self.assertEqual([c.args[0] for c in calls], ["SodiumXIV"] + ["DalamudPlugins"] * 6 + ["LithiumXIV"] * 3)
        for c in calls:
            self.assertEqual(c.kwargs.get("actions", False), c.args[1].startswith("actions/"))

    def test_no_mirror_after_failed_or_stale_shared_sync(self):
        for status, reads in [("failure", []), ("cancelled", []), ("success", [[entry(10)]] * 4)]:
            with self.subTest(status=status):
                self.api.reset_mock()
                self.api.side_effect = [[entry()], {"workflow_run_id": 1}, {"conclusion": status}, *reads]
                with self.assertRaises(RuntimeError):
                    feeds.main()
                self.assertNotIn("LithiumXIV", [c.args[0] for c in self.api.call_args_list])

    def test_later_release_must_also_reach_mirror(self):
        self.api.side_effect = [[entry()], {"workflow_run_id": 1}, {"conclusion": "success"},
                                [entry(12)], {"workflow_run_id": 2}, {"conclusion": "success"},
                                *([[entry()]] * 4)]
        with self.assertRaisesRegex(RuntimeError, "LithiumXIV"):
            feeds.main()

    def test_invalid_versions_links_and_ambiguous_entries(self):
        for entries in ([], [entry(), entry()], [dict(entry(), AssemblyVersion="0.17.11")],
                        [dict(entry(), DownloadLinkInstall="stale")], [dict(entry(), DownloadLinkUpdate="stale")]):
            with self.subTest(entries=entries), self.assertRaises(ValueError):
                self.api.return_value = entries
                feeds.published_version("LithiumXIV", "repo.json")

    def test_tag_requires_published_source_before_dispatch(self):
        self.api.return_value = [entry(10)]
        with self.assertRaisesRegex(RuntimeError, "SodiumXIV/repo.json"):
            feeds.main("v0.17.11")
        self.assertEqual(self.api.call_count, 4)
        self.assertTrue(all(c.args[0] == "SodiumXIV" for c in self.api.call_args_list))

    def test_no_blind_redispatch(self):
        self.api.side_effect = subprocess.TimeoutExpired("gh", 60)
        with self.assertRaises(subprocess.TimeoutExpired):
            feeds.dispatch("DalamudPlugins", "sync.yml")
        self.api.assert_called_once()


if __name__ == "__main__":
    unittest.main()
