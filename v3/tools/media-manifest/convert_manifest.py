"""Turn an approved Science Facility manifest into Logi Cool J library actions (review file only).

Input: a path-free Science Facility manifest (Shared Access contract "1", manifest schema "1").
Output: a JSON review file with `actions` and `bindings` in the same shape as the profile files
`library.actions.json` and `bindings.json`. The output never touches the live profile, and nothing here
talks to a device, a provider or the network. Logi Cool J runtime registers the provider later; until then
each binding fails cleanly with "Provider 'science-facility' is not available."

Usage:
  python convert_manifest.py manifest.json --out review/media-actions.json [--include-candidates]
"""
import argparse
import json
import re
import sys

CONTRACT_VERSION = "1"
MANIFEST_SCHEMA_VERSION = "1"
PROVIDER_ID = "science-facility"
CAPABILITY = "clip.open"
STATES = {"confirmed", "candidate", "ambiguous", "rejected", "unresolved", "unknown"}
FORBIDDEN_KEYS = {"path", "zip_file", "zip_member_path", "file_path", "absolute_path"}
ID_PATTERN = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")


class ManifestError(ValueError):
    pass


def _walk_keys(obj):
    if isinstance(obj, dict):
        for key, value in obj.items():
            yield key
            yield from _walk_keys(value)
    elif isinstance(obj, list):
        for value in obj:
            yield from _walk_keys(value)


def validate_manifest(manifest):
    """Refuse anything the consumer contract refuses. Returns the manifest unchanged."""
    if not isinstance(manifest, dict):
        raise ManifestError("manifest must be a JSON object")
    if manifest.get("contract_version") != CONTRACT_VERSION:
        raise ManifestError(f"contract_version {manifest.get('contract_version')!r} is not supported")
    if manifest.get("manifest_schema_version") != MANIFEST_SCHEMA_VERSION:
        raise ManifestError(f"manifest_schema_version {manifest.get('manifest_schema_version')!r} is not supported")
    leaked = FORBIDDEN_KEYS.intersection(_walk_keys(manifest))
    if leaked:
        raise ManifestError(f"manifest contains path fields: {sorted(leaked)}")
    if manifest.get("mode") not in {"confirmed-only", "include-candidates"}:
        raise ManifestError("mode must be confirmed-only or include-candidates")
    clips = manifest.get("clips")
    links = manifest.get("cross_media_links", [])
    if not isinstance(clips, list) or not isinstance(links, list):
        raise ManifestError("clips and cross_media_links must be lists")
    for item in clips + links:
        if not isinstance(item, dict) or item.get("evidence_state") not in STATES:
            raise ManifestError(f"unknown or missing evidence_state on {item.get('clip_id', '?') if isinstance(item, dict) else '?'}")
        if manifest["mode"] == "confirmed-only" and item["evidence_state"] != "confirmed":
            raise ManifestError("confirmed-only manifest contains a non-confirmed item")
    return manifest


def _clip_action(clip):
    clip_id = clip.get("clip_id")
    if not isinstance(clip_id, str) or not ID_PATTERN.match(clip_id):
        raise ManifestError(f"clip_id {clip_id!r} is not a safe identifier")
    state = clip["evidence_state"]
    confirmed = state == "confirmed"
    action = {
        "id": f"sf.clip.{clip_id}",
        "name": f"Science Facility clip {clip_id}",
        "description": f"Open clip {clip_id} through the Science Facility provider. Evidence state: {state}.",
        "category": "Open / Navigate",
        "secondaryCategories": [],
        "providerId": PROVIDER_ID,
        "ownerProjectId": "science-facility",
        "inputs": [],
        "output": None,
        "risk": "read",
        "riskDetails": "Read-only lookup through the provider; no file is written or executed by this action.",
        "confirmation": "none",
        "surfaces": ["dashboard"],
        "contexts": [],
        "composable": False,
        "readiness": "working" if confirmed else "candidate",
        "evidence": [],
        "migrationNotes": "Generated from a Science Facility manifest. Review before merging into the live profile.",
        "display": {"icon": None, "colorToken": None, "label": clip_id, "badge": state, "liveStateMapping": None},
    }
    binding = {
        "actionId": action["id"],
        "kind": "provider",
        "parameters": {"providerId": PROVIDER_ID, "capability": CAPABILITY, "clipId": clip_id},
    }
    return action, binding


def convert(manifest, include_candidates=False):
    """Return (review_document, report). Only confirmed clips unless include_candidates is set."""
    validate_manifest(manifest)
    actions, bindings = [], []
    skipped_state = 0
    for clip in manifest["clips"]:
        if clip["evidence_state"] != "confirmed" and not include_candidates:
            skipped_state += 1
            continue
        action, binding = _clip_action(clip)
        actions.append(action)
        bindings.append(binding)
    report = {
        "project": manifest.get("project"),
        "manifest_mode": manifest["mode"],
        "clips_converted": len(actions),
        "clips_skipped_not_confirmed": skipped_state,
        "cross_media_links_skipped": len(manifest.get("cross_media_links", [])),
        "candidates_included": bool(include_candidates),
    }
    document = {
        "schema": "logi-cool-j.media-review/1",
        "source_provider": manifest.get("provider"),
        "source_contract_version": CONTRACT_VERSION,
        "note": "Review file. Merge into profile/library.actions.json and bindings.json only after owner approval.",
        "actions": actions,
        "bindings": bindings,
    }
    return document, report


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("manifest", help="path to a Science Facility manifest JSON")
    parser.add_argument("--out", required=True, help="review file to write (never the live profile)")
    parser.add_argument("--include-candidates", action="store_true", help="also convert non-confirmed clips (labelled)")
    args = parser.parse_args(argv)
    try:
        with open(args.manifest, encoding="utf-8") as fh:
            manifest = json.load(fh)
        document, report = convert(manifest, include_candidates=args.include_candidates)
    except (OSError, json.JSONDecodeError, ManifestError) as exc:
        print(f"media manifest refused: {exc}", file=sys.stderr)
        return 2
    with open(args.out, "w", encoding="utf-8") as fh:
        json.dump(document, fh, indent=2, sort_keys=True)
        fh.write("\n")
    print(json.dumps(report, indent=2, sort_keys=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
