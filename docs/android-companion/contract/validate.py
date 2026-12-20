"""Valida os exemplos sintéticos do kit; não toca na rede."""
from pathlib import Path
import json
from jsonschema import Draft202012Validator, FormatChecker

root = Path(__file__).parent
def read(rel):
    return json.loads((root / rel).read_text(encoding="utf-8"))

schema = read("snapshot.schema.json")
Draft202012Validator.check_schema(schema)
validator = Draft202012Validator(schema, format_checker=FormatChecker())
for name in ("valid", "stale", "empty", "invalid"):
    sample = read(f"fixtures/snapshot-{name}.json")
    errors = list(validator.iter_errors(sample))
    assert bool(errors) == (name == "invalid"), (name, errors)
    if not errors:
        ids = [a["accountId"] for a in sample["accounts"]]
        assert len(ids) == len(set(ids)), "ID de conta duplicado"
        for account in sample["accounts"]:
            ids = [m["metricId"] for m in account["limits"]]
            assert len(ids) == len(set(ids)), "ID de métrica duplicado"
    print(f"{name}: OK")
sample = read("fixtures/snapshot-valid.json")
providers = [a["provider"] for a in sample["accounts"]]
assert providers.count("claude") == 2 and providers.count("antigravity") == 3
# Métricas que o Windows emite hoje (UsageMappers*.cs); ver M0-NOTES.md.
known = {
    "codex": {"session", "weekly"},
    "claude": {"session", "weekly", "sonnet"},
    "antigravity": {"gemini-5h", "gemini-weekly", "argon", "3p-5h", "3p-weekly"},
}
for name in ("valid", "stale", "invalid"):
    for account in read(f"fixtures/snapshot-{name}.json")["accounts"]:
        for limit in account["limits"]:
            assert limit["metricId"] in known[account["provider"]], (name, account["accountId"], limit["metricId"])
            window = limit["windowId"]
            assert window is None or window.startswith(limit["metricId"] + ":"), (name, account["accountId"], window)
assert "test-anti-2" in [a["accountId"] for a in sample["accounts"]]

# Optional root staleTtlSeconds: positive integer, null (manual mode), or omitted.
for valid_ttl in (1200, 2100, None):
    candidate = dict(sample, staleTtlSeconds=valid_ttl)
    errors = list(validator.iter_errors(candidate))
    assert not errors, (valid_ttl, errors)
for invalid_ttl in (0, -60, 12.5, "2100", True):
    candidate = dict(sample, staleTtlSeconds=invalid_ttl)
    errors = list(validator.iter_errors(candidate))
    assert errors, f"staleTtlSeconds={invalid_ttl!r} should be rejected"

print("4 fixtures OK; múltiplas contas e staleTtlSeconds verificados")
