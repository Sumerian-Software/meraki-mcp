"""Slim the Meraki OpenAPI document to what the API catalog reads.

Usage: python3 -I tools/spec/slim.py <spec3.json> <output.json>
"""
import json
import sys

OPERATION_KEYS = ("tags", "summary", "description", "operationId", "parameters", "requestBody", "security", "deprecated")
DROPPED_KEYS = {"example", "examples"}


def prune(node, in_properties=False):
    if isinstance(node, dict):
        return {
            key: prune(value, key == "properties" and not in_properties)
            for key, value in node.items()
            if in_properties or key not in DROPPED_KEYS
        }
    if isinstance(node, list):
        return [prune(value) for value in node]
    return node


def slim_operation(operation):
    return {key: prune(operation[key]) for key in OPERATION_KEYS if key in operation}


def main(source, target):
    with open(source, encoding="utf-8") as handle:
        spec = json.load(handle)
    paths = {}
    for path, item in spec["paths"].items():
        paths[path] = {
            key: slim_operation(value) if isinstance(value, dict) else prune(value)
            for key, value in item.items()
        }
    slim = {
        "openapi": spec["openapi"],
        "info": {key: spec["info"][key] for key in ("title", "version") if key in spec["info"]},
        "paths": paths,
        "components": {"securitySchemes": spec["components"]["securitySchemes"]},
    }
    with open(target, "w", encoding="utf-8") as handle:
        json.dump(slim, handle, ensure_ascii=False, separators=(",", ":"))
        handle.write("\n")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
