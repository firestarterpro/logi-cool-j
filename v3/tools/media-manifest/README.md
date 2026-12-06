# Science Facility manifest to Logi review file

Converts an approved, path-free Science Facility manifest (Shared Access contract `"1"`, manifest schema `"1"`) into a review file with library `actions` and `bindings`, in the shape of `profile/library.actions.json` and `profile/bindings.json`.

- Default: confirmed clips only. `--include-candidates` adds the other states, each labelled in `display.badge`.
- Cross-media links are counted and skipped. They need a separate design.
- Each clip becomes `sf.clip.<clip_id>`: `Open / Navigate`, risk `read`, no confirmation, dashboard surface only, and a `provider` binding (`providerId: science-facility`, `capability: clip.open`).
- Nothing executes. Until a `science-facility` provider adapter is registered, each binding fails with "Provider 'science-facility' is not available."
- Never writes to the live profile. The owner reviews the output and merges it by hand.

```
python convert_manifest.py fixtures/manifest.synthetic.json --out review/media-actions.json --include-candidates
python -m unittest -v test_convert_manifest
```

Synthetic fixture only. Do not commit real manifests, paths or media.
