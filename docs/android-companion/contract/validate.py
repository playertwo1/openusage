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
print("4 fixtures OK; múltiplas contas verificadas")
