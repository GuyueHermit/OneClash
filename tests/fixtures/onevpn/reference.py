"""Regenerate the structural oracle, using only two pinned Git blobs.

Run with Python 3.11+ and PyYAML 6.0.3. The normal test run uses the committed
templates without Python or a second checkout. No OneVPN modules are imported.
"""
import argparse
import ast
import hashlib
import ipaddress
from pathlib import Path
import subprocess
from types import SimpleNamespace
from typing import NamedTuple, Optional, Tuple

import yaml


def read_blob(repo, file, expected):
    raw = subprocess.check_output(["git", "-C", str(repo), "show", "v2.7.1:" + file])
    digest = hashlib.sha1(b"blob %d\0" % len(raw) + raw).hexdigest()
    if digest != expected:
        raise ValueError("Unexpected reference revision in " + file)
    return ast.parse(raw.decode("utf-8"), filename=file)


def load_reference(repo):
    profiles = read_blob(repo, "profiles.py", "d9b44deb5387eda5b1f7abb78c6d3db36b83614f")
    downloads = read_blob(repo, "downloads.py", "d8752fd28c2499c34638500350e0df384dfd8e99")
    mirrors = next(ast.literal_eval(n.value) for n in downloads.body
                   if isinstance(n, ast.Assign) and isinstance(n.targets[0], ast.Name)
                   and n.targets[0].id == "RULES")
    scope = dict(NamedTuple=NamedTuple, Optional=Optional, Tuple=Tuple,
                 ipaddress=ipaddress, downloads=SimpleNamespace(RULES=mirrors, GEO_BASE=""),
                 bindings=lambda settings: None, portal=SimpleNamespace(rules_path=lambda _: "/samples/"))
    allowed = set("""ClientIPv6 client_ipv6_effect _split_dns priority_rules split_rules enabled_rules
                  remote_rules profile check_url checked_nodes stable_keys server_and_clients
                  is_ip resolvers server_dns doh web_origin""".split())
    # Only the exact pinned pure transformations and constant tables. No imports,
    # installer, CLI, filesystem, certificate generation, or service entry point.
    subset = [n for n in profiles.body if isinstance(n, ast.Assign) and 17 <= n.lineno <= 149
              or isinstance(n, (ast.ClassDef, ast.FunctionDef)) and n.name in allowed]
    exec(compile(ast.Module(body=subset, type_ignores=[]), "<pinned-profile>", "exec"), scope)
    return scope


def render(scope, full):
    keys = list(scope["NODES"] if full else scope["RECOMMENDED"])
    ports = {k: 32100 + i for i, k in enumerate(scope["NODES"])}
    ports["web"] = 32200
    settings = dict(nodes=keys, host="127.0.0.1", ports=ports, naive_port=32120)
    identity = {k: "fixture-" + k for k in keys + ["naive"]}
    placeholders = {"pw": identity, "uuid": identity, "ss": "fixture-ss",
                    "reality": {"private": "", "public": "fixture-public"}, "short_id": "fixture-id",
                    "wg_client": {"public": "", "private": "fixture-client"},
                    "wg_server": {"private": "", "public": "fixture-peer"}, "wg_psk": "fixture-psk",
                    "ovpn": {k: "fixture-" + k for k in ("server.crt", "server.key", "ca.crt",
                                                         "client.crt", "client.key", "wrap")}}
    _, nodes = scope["server_and_clients"](settings, placeholders, "", "")
    nodes["hy2"].update(ports=f"{ports['hy2']},32130-32131", **{"hop-interval": 30})
    settings["allow_domains"] = ["allowed.ads.invalid"]
    result = scope["profile"](list(nodes.values()), policy=settings, token="fixture")
    # Substitute only service authorities. Keep HTTPS, dual-stack addressing,
    # proxy suffixes, resolver order, count and type. System rules stay system.
    locators = dict(zip(["223.5.5.5", "223.6.6.6", "doh.pub", *scope["resolvers"]("dual")],
                        range(32300, 32307)))

    def local(value):
        if value == "system":
            return value
        for name, port in locators.items():
            authority = "[" + name + "]" if ":" in name else name
            if value.startswith("https://" + authority + "/"):
                host = "[::1]" if ":" in name else "127.0.0.1"
                return value.replace(authority + "/", f"{host}:{port}/")
        raise ValueError("Unexpected DNS source")

    dns = result["dns"]
    for key in ["default-nameserver", "proxy-server-nameserver", "nameserver"]:
        dns[key] = list(map(local, dns[key]))
    for key, values in dns["nameserver-policy"].items():
        dns["nameserver-policy"][key] = list(map(local, values))
    for node in result["proxies"]:
        if "dns" in node:
            node["dns"] = ["127.0.0.1", "127.0.0.2", "::1", "::1"]
    for group in result["proxy-groups"][1:]:
        group["url"] = "https://127.0.0.1:32400/generate_204"
    return yaml.safe_dump(result, sort_keys=False, width=120, allow_unicode=True).encode("utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("reference", type=Path)
    parser.add_argument("--write", action="store_true")
    args = parser.parse_args()
    source = load_reference(args.reference)
    for sample in ["recommended", "full"]:
        path = Path(__file__).with_name(sample + ".yaml")
        body = render(source, sample == "full")
        if args.write:
            path.write_bytes(body)
        if path.read_bytes().replace(b"\r\n", b"\n") != body:
            raise ValueError("Structural difference in " + sample)
        print(sample, hashlib.sha256(body).hexdigest())
