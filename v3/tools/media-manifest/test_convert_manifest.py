"""Tests for the Science Facility manifest converter. Synthetic data only; run: python -m unittest -v"""
import copy
import json
import os
import tempfile
import unittest
from pathlib import Path

import convert_manifest as cm

FIXTURE = Path(__file__).parent / "fixtures" / "manifest.synthetic.json"


def load_fixture():
    with open(FIXTURE, encoding="utf-8") as fh:
        return json.load(fh)


class ConvertTests(unittest.TestCase):
    def test_default_converts_only_confirmed_clips(self):
        doc, report = cm.convert(load_fixture())
        self.assertEqual([a["id"] for a in doc["actions"]], ["sf.clip.clip-a"])
        self.assertEqual(report["clips_converted"], 1)
        self.assertEqual(report["clips_skipped_not_confirmed"], 2)
        self.assertEqual(report["cross_media_links_skipped"], 1)

    def test_include_candidates_labels_every_state(self):
        doc, report = cm.convert(load_fixture(), include_candidates=True)
        badges = {a["display"]["label"]: a["display"]["badge"] for a in doc["actions"]}
        self.assertEqual(badges, {"clip-a": "confirmed", "clip-b": "ambiguous", "clip-c": "candidate"})
        readiness = {a["id"]: a["readiness"] for a in doc["actions"]}
        self.assertEqual(readiness["sf.clip.clip-a"], "working")
        self.assertEqual(readiness["sf.clip.clip-b"], "candidate")
        self.assertTrue(report["candidates_included"])

    def test_binding_is_provider_read_with_no_path(self):
        doc, _ = cm.convert(load_fixture(), include_candidates=True)
        for binding in doc["bindings"]:
            self.assertEqual(binding["kind"], "provider")
            self.assertEqual(binding["parameters"]["providerId"], "science-facility")
            self.assertEqual(binding["parameters"]["capability"], "clip.open")
            self.assertNotIn("path", binding["parameters"])
        for action in doc["actions"]:
            self.assertEqual(action["risk"], "read")
            self.assertEqual(action["confirmation"], "none")
            self.assertEqual(action["surfaces"], ["dashboard"])

    def test_output_has_no_path_fields(self):
        doc, _ = cm.convert(load_fixture(), include_candidates=True)
        self.assertFalse(cm.FORBIDDEN_KEYS.intersection(cm._walk_keys(doc)))

    def test_every_action_has_required_profile_fields(self):
        doc, _ = cm.convert(load_fixture(), include_candidates=True)
        required = {"id", "name", "category", "providerId", "risk", "confirmation", "readiness"}
        for action in doc["actions"]:
            self.assertTrue(required.issubset(action), action)

    def test_every_binding_points_at_a_generated_action(self):
        doc, _ = cm.convert(load_fixture(), include_candidates=True)
        ids = {a["id"] for a in doc["actions"]}
        self.assertEqual({b["actionId"] for b in doc["bindings"]}, ids)


class RefusalTests(unittest.TestCase):
    def assertRefused(self, manifest):
        with self.assertRaises(cm.ManifestError):
            cm.convert(manifest)

    def test_unknown_contract_refused(self):
        m = load_fixture(); m["contract_version"] = "9"
        self.assertRefused(m)

    def test_unknown_manifest_schema_refused(self):
        m = load_fixture(); m["manifest_schema_version"] = "2"
        self.assertRefused(m)

    def test_path_bearing_manifest_refused(self):
        m = load_fixture(); m["clips"][0]["zip_member_path"] = "sounds/a.wav"
        self.assertRefused(m)

    def test_unknown_evidence_state_refused(self):
        m = load_fixture(); m["clips"][0]["evidence_state"] = "maybe"
        self.assertRefused(m)

    def test_confirmed_only_with_candidate_refused(self):
        m = load_fixture(); m["mode"] = "confirmed-only"
        self.assertRefused(m)

    def test_unsafe_clip_id_refused(self):
        m = load_fixture(); m["clips"][0]["clip_id"] = "../../etc/x"
        self.assertRefused(m)

    def test_non_object_refused(self):
        self.assertRefused(["not", "an", "object"])


class CliTests(unittest.TestCase):
    def test_cli_writes_review_file_and_refuses_bad_input(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = os.path.join(tmp, "review.json")
            self.assertEqual(cm.main([str(FIXTURE), "--out", out, "--include-candidates"]), 0)
            with open(out, encoding="utf-8") as fh:
                written = json.load(fh)
            self.assertEqual(len(written["actions"]), 3)
            bad = os.path.join(tmp, "bad.json")
            with open(bad, "w", encoding="utf-8") as fh:
                json.dump({"contract_version": "9"}, fh)
            self.assertEqual(cm.main([bad, "--out", os.path.join(tmp, "never.json")]), 2)
            self.assertFalse(os.path.exists(os.path.join(tmp, "never.json")))


if __name__ == "__main__":
    unittest.main()
