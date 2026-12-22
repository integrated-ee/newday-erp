#!/usr/bin/env python3
"""Third-party notices for what New Day ERP ships (#658).

    python3 tools/third-party-notices.py generate   # writes THIRD-PARTY-NOTICES.md and the server's licence texts
    python3 tools/third-party-notices.py check      # exit 1 if a file is stale or a licence is not allowed

What ships is what the two container images hold:
- the server: `dotnet publish src/NewDay.Server` (src/NewDay.Server/Dockerfile). Its NuGet packages, direct and
  transitive, are read from src/NewDay.Server/obj/project.assets.json, so restore or build that project first.
  Each package's licence comes from its .nuspec in the NuGet global packages folder.
- the web app: the Vite bundle of web/ (web/Dockerfile). Its npm packages are the entries of the committed
  web/package-lock.json not marked dev; the lock file records each package's licence.
- the fonts embedded in generated PDFs (src/NewDay.Modules.Documents/Fonts/).

Test kits (NewDay.Kernel.Testing), the local orchestrator (NewDay.AppHost), tools/ and spikes/ do not ship.

Third-party files that are committed for the tests only (TEST_DATA) are in no image, but the public repository
distributes them, so they have a section of their own. Their licences are approved one by one by the product owner and
are not held to the allowed list; `check` pins each file by its SHA-256.

The licences ask for their text, and Apache-2.0 for the package's NOTICE, in every copy, so the images carry them:
- src/NewDay.Server/THIRD-PARTY-LICENSES.txt, written here: the licence and notice files each NuGet package ships,
  and for a package that ships none, the text of the licence it names (tools/licences/, from SPDX) with its copyright.
  The server image copies it to /app/licenses/.
- the web app's texts are collected from node_modules when the bundle is built (web/scripts/third-party-licenses.mjs),
  because node_modules is not there when local CI runs this check.
"""
import hashlib
import json
import os
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
OUT = ROOT / "THIRD-PARTY-NOTICES.md"
LICENCES_OUT = ROOT / "src/NewDay.Server/THIRD-PARTY-LICENSES.txt"
TEMPLATES = ROOT / "tools/licences"
# Files at a package's root that carry its licence or notices.
# Same pattern as web/scripts/third-party-licenses.mjs; keep the two in step.
LICENCE_FILE = re.compile(
    r"(?i)^(licen[cs]e|copying|notice|third[-_]?party[-_]?notices?)([-_][a-z0-9]+)?(\.(txt|md|markdown|rtf))?$")
OWN_LICENCE = re.compile(r"(?i)^(licen[cs]e|copying)")
# Texts for one package, from its upstream repository at the shipped version: `<package>.txt` replaces the SPDX text
# (the PostgreSQL licence names its holder in the disclaimer; BSD names it in clause 3), `<package>.NOTICE.txt` is an
# upstream NOTICE the package does not ship. See tools/licences/README.md.
PACKAGE_TEXTS = TEMPLATES / "packages"
# Licences whose text names the holder outside the copyright line: the SPDX text would name the wrong party.
NEEDS_PACKAGE_TEXT = {"PostgreSQL"}
ASSETS = ROOT / "src/NewDay.Server/obj/project.assets.json"
LOCK = ROOT / "web/package-lock.json"

# CLAUDE.md, "Dependencies": MIT, Apache-2.0, BSD, PostgreSQL. 0BSD is the zero-clause BSD licence.
ALLOWED = {"MIT", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "0BSD", "PostgreSQL"}

# Packages whose .nuspec names its licence only by URL (older packages): the URLs NuGet uses for an SPDX id. Any other
# URL is not recognised and fails the check, so that a person reads it and adds the package here.
LICENCE_BY_URL = {
    "https://licenses.nuget.org/MIT": "MIT",
    "https://licenses.nuget.org/Apache-2.0": "Apache-2.0",
}

# Licence files read by a person, pinned by their SHA-256: if the file changes, the check fails until it is read again.
REVIEWED_LICENCE_FILES = {
    # Apache-2.0, then the licences of binaries bundled in the package: Json.NET (MIT), Castle.Core and log4net
    # (both Apache-2.0).
    "798bbcb287c88bed7c526521e77274b8b8361a800af42a21ad9430be6c064faa": "Apache-2.0 AND MIT",
}

FONTS = [
    ("Roboto 2.138", "Apache-2.0", "Google", "src/NewDay.Modules.Documents/Fonts/LICENSE-Roboto.txt",
     "Embedded in every generated PDF."),
]

# Third-party files committed unmodified for the tests only, never shipped: name, version, licence (approved by name by
# the product owner), copyright, source address, SHA-256, committed file, licence text.
TEST_DATA = [
    # docs/specs/annual-report.md E7 (#89).
    ("et-gaap taxonomy package", "2026-01-01", "EUPL 1.1", "Copyright (C) 2026 Centre of Registers and Information Systems",
     "https://xbrl.eesti.ee/wp-content/uploads/2026/02/et-gaap_2026-01-01.zip",
     "52a715e2d41fa1a701d961b89aab52512e90c56f4b57cfe170e759d737956aaa",
     "tests/NewDay.Conformance.EE.Tests/Package/et-gaap_2026-01-01.zip",
     "tests/NewDay.Conformance.EE.Tests/Package/EUPL-1.1.txt"),
]


def package_folders(assets: dict) -> list[pathlib.Path]:
    """Where restore put the packages: the folders project.assets.json records, then the usual defaults."""
    folders = [pathlib.Path(f) for f in assets.get("packageFolders", {})]
    env = os.environ.get("NUGET_PACKAGES")
    if env:
        folders.append(pathlib.Path(env))
    folders.append(pathlib.Path.home() / ".nuget" / "packages")
    return folders


MIT_GRANT = "Permission is hereby granted, free of charge, to any person obtaining a copy"
MIT_WARRANTY = 'THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND'


def is_mit(text: str) -> bool:
    """The MIT text with its copyright line, and nothing much else (an addition would make it longer)."""
    return MIT_GRANT in text and MIT_WARRANTY in text and len(text) < 1400


def licence_from_file(path: pathlib.Path) -> str:
    """A package that ships its licence as a file. Recognised: the Apache-2.0 text, the MIT text, and the Apache-2.0
    text followed by MIT texts of bundled code. Anything else is named as the file, which fails the check."""
    if path.exists() and hashlib.sha256(path.read_bytes()).hexdigest() in REVIEWED_LICENCE_FILES:
        return REVIEWED_LICENCE_FILES[hashlib.sha256(path.read_bytes()).hexdigest()]
    raw = path.read_text(encoding="utf-8", errors="replace") if path.exists() else ""
    text = " ".join(re.sub(r"(?m)^\s*\|", "", raw).split())  # some files quote bundled licences with a leading |
    if text.startswith("Apache License Version 2.0, January 2004") and "END OF TERMS AND CONDITIONS" in text:
        rest = text.split("limitations under the License.", 1)[-1].strip() if "APPENDIX" in text else \
            text.split("END OF TERMS AND CONDITIONS", 1)[1].strip()
        if not rest:
            return "Apache-2.0"
        if rest.count(MIT_GRANT) >= 1 and all(is_mit(MIT_GRANT + part) for part in rest.split(MIT_GRANT)[1:]):
            return "Apache-2.0 AND MIT"
        return f"see {path.name} in the package"
    if is_mit(text):
        return "MIT"
    return f"see {path.name} in the package"


def ships(name: str, version: str, assets: dict) -> bool:
    """A package ships when it puts something in the output: runtime, native or resource assets other than the
    empty placeholder `_._`. Analyzer-only and build-only packages do not."""
    for libs in assets["targets"].values():
        lib = libs.get(f"{name}/{version}", {})
        for kind in ("runtime", "native", "runtimeTargets", "resource"):
            if any(not k.endswith("_._") for k in lib.get(kind, {})):
                return True
    return False


def nuget_packages() -> list[dict]:
    if not ASSETS.exists():
        sys.exit(f"{ASSETS.relative_to(ROOT)} is missing: run `dotnet restore src/NewDay.Server` first.")
    assets = json.loads(ASSETS.read_text(encoding="utf-8"))
    folders = package_folders(assets)
    rows = []
    for key, lib in assets["libraries"].items():
        if lib.get("type") != "package":
            continue
        name, version = key.split("/", 1)
        if not ships(name, version, assets):
            continue
        relative = pathlib.Path(lib.get("path") or f"{name.lower()}/{version.lower()}") / f"{name.lower()}.nuspec"
        nuspec = next((f / relative for f in folders if (f / relative).exists()), None)
        if nuspec is None:
            sys.exit(f"{relative} is not in any package folder: restore src/NewDay.Server first.")
        meta = ET.parse(nuspec).getroot()
        ns = {"n": meta.tag.split("}")[0].strip("{")} if meta.tag.startswith("{") else {"n": ""}

        def field(tag: str) -> str:
            el = meta.find(f"n:metadata/n:{tag}", ns) if ns["n"] else meta.find(f"metadata/{tag}")
            return (el.text or "").strip() if el is not None and el.text else ""

        lic_el = meta.find("n:metadata/n:license", ns) if ns["n"] else meta.find("metadata/license")
        files = {f for f in nuspec.parent.iterdir() if f.is_file() and LICENCE_FILE.match(f.name)}
        if lic_el is not None and lic_el.get("type") == "file":
            named = nuspec.parent / (lic_el.text or "").strip()
            lic = licence_from_file(named)
            if named.is_file():
                files.add(named)  # the licence file the package names, wherever it is in the package
        else:
            lic = field("license") or LICENCE_BY_URL.get(field("licenseUrl"), field("licenseUrl") or "unknown")
        rows.append({
            "name": name, "version": version, "licence": lic,
            "copyright": field("copyright") or (f"Authors: {field('authors')}" if field("authors") else ""),
            "url": field("projectUrl"),
            "files": sorted(files, key=lambda f: f.name.lower()),
            "named_file": lic_el is not None and lic_el.get("type") == "file",
        })
    return sorted(rows, key=lambda r: r["name"].lower())


def npm_packages() -> list[dict]:
    lock = json.loads(LOCK.read_text(encoding="utf-8"))
    rows = []
    for path, pkg in lock["packages"].items():
        if not path or pkg.get("dev") or pkg.get("devOptional"):
            continue
        name = path.split("node_modules/")[-1]
        lic = pkg.get("license", "unknown")
        if not isinstance(lic, str):  # the legacy object or array forms: not recognised, so the check fails
            lic = f"unrecognised licence field: {json.dumps(lic)}"
        rows.append({"name": name, "version": pkg.get("version", ""), "licence": lic})
    unique = {(r["name"], r["version"]): r for r in rows}  # one package nested under several paths: one row
    return sorted(unique.values(), key=lambda r: (r["name"].lower(), r["version"]))


def allowed(expression: str) -> bool:
    """An SPDX expression is allowed when the licensee may pick a branch of it whose licences are all allowed. OR binds
    loosest, then AND; parentheses group. `X WITH exception` and anything unparsed are not allowed (fail closed)."""
    tokens = re.findall(r"\(|\)|[^\s()]+", expression)
    pos = 0

    def parse_or() -> bool:
        nonlocal pos
        ok = parse_and()
        while pos < len(tokens) and tokens[pos] == "OR":
            pos += 1
            ok = parse_and() or ok
        return ok

    def parse_and() -> bool:
        nonlocal pos
        ok = parse_atom()
        while pos < len(tokens) and tokens[pos] == "AND":
            pos += 1
            ok = parse_atom() and ok
        return ok

    def parse_atom() -> bool:
        nonlocal pos
        if pos >= len(tokens):
            raise ValueError
        tok = tokens[pos]
        pos += 1
        if tok == "(":
            ok = parse_or()
            if pos >= len(tokens) or tokens[pos] != ")":
                raise ValueError
            pos += 1
            return ok
        if tok in ("OR", "AND", "WITH", ")"):
            raise ValueError
        if pos < len(tokens) and tokens[pos] == "WITH":
            pos += 2
            return False
        return tok in ALLOWED

    try:
        ok = parse_or()
        return ok and pos == len(tokens)
    except ValueError:
        return False


def self_test() -> None:
    cases = {
        "MIT": True, "Apache-2.0 AND MIT": True, "(MIT OR GPL-3.0-only)": True, "GPL-3.0-only": False,
        "(MIT AND CC-BY-NC-4.0) OR GPL-3.0-only": False, "GPL-3.0-only OR (MIT AND SSPL-1.0)": False,
        "MIT OR (Apache-2.0 AND BSD-3-Clause)": True, "Apache-2.0 WITH LLVM-exception": False, "": False,
        "see LICENSE in the package": False, "MIT AND": False,
    }
    for expression, expected in cases.items():
        assert allowed(expression) is expected, (expression, expected)


def normalise(raw: bytes) -> str:
    """A licence file as text: no byte-order mark, LF line ends, no trailing spaces or blank edges."""
    text = raw.decode("utf-8", errors="replace").lstrip("\ufeff").replace("\r\n", "\n").replace("\r", "\n")
    return "\n".join(line.rstrip() for line in text.split("\n")).strip("\n") + "\n"


def licence_ids(expression: str) -> list[str]:
    return sorted({t for t in re.findall(r"[^\s()]+", expression) if t not in ("AND", "OR", "WITH")})


RULE = "=" * 100


def render_licences(nuget: list[dict]) -> str:
    """The server image's licence texts: the files the packages ship and the upstream notices kept here, each distinct
    text once; then, for each package without a licence file of its own, its upstream licence kept here or the SPDX
    text of the licence it names. Call only when every licence is allowed."""
    texts: dict[str, list[str]] = {}
    names: dict[str, str] = {}

    def add(text: str, name: str, package: str) -> None:
        texts.setdefault(text, []).append(package)
        names.setdefault(text, name)

    own: list[tuple[dict, pathlib.Path]] = []
    bare: dict[str, list[dict]] = {}
    for r in nuget:
        package = f"{r['name']} {r['version']}"
        for f in r["files"]:
            add(normalise(f.read_bytes()), f.name, package)
        notice = PACKAGE_TEXTS / f"{r['name']}.NOTICE.txt"
        if notice.exists():
            add(normalise(notice.read_bytes()), f"NOTICE (upstream, {notice.relative_to(ROOT).as_posix()})", package)
        # A package that ships only a notices file still needs the text of its own licence.
        if r["named_file"] or any(OWN_LICENCE.match(f.name) for f in r["files"]):
            continue
        upstream = PACKAGE_TEXTS / f"{r['name']}.txt"
        if upstream.exists():
            own.append((r, upstream))
            continue
        for lid in licence_ids(r["licence"]):
            if lid not in ALLOWED:
                continue  # the other branch of an OR; a disallowed AND is reported before this is called
            if lid in NEEDS_PACKAGE_TEXT:
                sys.exit(f"{package} is under {lid}, whose text names its holder: add the package's own licence "
                         f"text as {(PACKAGE_TEXTS / (r['name'] + '.txt')).relative_to(ROOT).as_posix()}.")
            bare.setdefault(lid, []).append(r)
    lines = [
        "Third-party licences: the New Day ERP server",
        "",
        "New Day ERP is licensed under the GNU Affero General Public License, version 3 only (LICENSE, next to this",
        "file in the image). The server ships the NuGet packages below, each under its own licence. This file holds",
        "their licence texts and notices; THIRD-PARTY-NOTICES.md lists every package with its version and project.",
        "The licence of the embedded Roboto font is LICENSE-Roboto.txt, next to this file.",
        "",
        "Generated by tools/third-party-notices.py; do not edit by hand.",
        "",
        "",
        "PART 1: LICENCE AND NOTICE FILES OF THE PACKAGES",
        "",
        "The files the packages ship, and NOTICE files of their upstream projects that the packages do not ship.",
        "",
    ]
    for text, packages in sorted(texts.items(), key=lambda kv: (kv[1][0].lower(), names[kv[0]].lower())):
        lines += [RULE, f"{names[text]} of: {', '.join(packages)}", RULE, "", text]
    lines += [
        "",
        "PART 2: LICENCES OF PACKAGES THAT SHIP NO LICENCE FILE OF THEIR OWN",
        "",
        "Some of these ship only the notices in part 1. Where the package's upstream repository has a licence file, it",
        "is given as it reads there at the shipped version. Otherwise the licence the package names in its metadata",
        "follows as SPDX publishes it, with the copyright or author information from the package metadata.",
        "",
    ]
    for r, upstream in own:
        lines += [RULE, f"{r['name']} {r['version']} ({r['licence']}): upstream licence file, {r['url']}", RULE, "",
                  normalise(upstream.read_bytes())]
    for lid in sorted(bare, key=str.lower):
        template = TEMPLATES / f"{lid}.txt"
        if not template.exists():
            sys.exit(f"No licence text for {lid} in {TEMPLATES.relative_to(ROOT).as_posix()}: add it from SPDX.")
        lines += [RULE, lid, RULE, ""]
        for r in bare[lid]:
            info = r["copyright"] or "no copyright or author information in the package"
            lines.append(f"{r['name']} {r['version']} ({r['licence']}): {info}")
        lines += ["", template.read_text(encoding="utf-8")]
    return "\n".join(lines)


def test_data_problems() -> list[str]:
    """A test-only file that is missing or is not the pinned one, or whose licence text is missing."""
    problems = []
    for name, _, _, _, _, sha256, path, text in TEST_DATA:
        file = ROOT / path
        if not file.is_file():
            problems.append(f"{name}: {path} is missing")
        elif hashlib.sha256(file.read_bytes()).hexdigest() != sha256:
            problems.append(f"{name}: {path} is not the file with SHA-256 {sha256}")
        if not (ROOT / text).is_file():
            problems.append(f"{name}: its licence text {text} is missing")
    return problems


def cell(text: str) -> str:
    return text.replace("|", "\\|").replace("\n", " ")


def render() -> tuple[str, list[dict], list[str]]:
    nuget, npm = nuget_packages(), npm_packages()
    bad = [f"NuGet {r['name']} {r['version']}: {r['licence']}" for r in nuget if not allowed(r["licence"])]
    bad += [f"npm {r['name']} {r['version']}: {r['licence']}" for r in npm if not allowed(r["licence"])]
    bad += [f"font {f[0]}: {f[1]}" for f in FONTS if not allowed(f[1])]

    lines = [
        "# Third-party notices",
        "",
        "New Day ERP is licensed under the GNU Affero General Public License, version 3 only ([LICENSE](LICENSE)). It",
        "ships the third-party components below, each under its own licence. This file lists what the two container",
        "images hold: the server (`src/NewDay.Server`) and the web app (`web/`). Test kits, the local orchestrator",
        "(`src/NewDay.AppHost`), `tools/` and `spikes/` do not ship and are not listed. The last section lists test",
        "data that is in the repository only.",
        "",
        "Generated by `python3 tools/third-party-notices.py generate` (`py -3` on Windows); do not edit by hand. Run it",
        "again when a dependency changes. Local CI runs `check`, which fails when this file is out of date or a licence",
        "is not on the allowed list (MIT, Apache-2.0, BSD, PostgreSQL).",
        "",
        "## Runtime",
        "",
        "The server runs on .NET and ASP.NET Core (MIT), in the `mcr.microsoft.com/dotnet/aspnet` image. The web app",
        "is served by nginx (BSD-2-Clause), in the `nginxinc/nginx-unprivileged` image. Those images carry their own",
        "notices.",
        "",
        "## Fonts",
        "",
        "| Font | Licence | Copyright | Licence text | Use |",
        "|---|---|---|---|---|",
    ]
    for name, lic, holder, path, use in FONTS:
        lines.append(f"| {name} | {lic} | {holder} | [`{path}`]({path}) | {use} |")
    lines += [
        "",
        f"## Server: NuGet packages ({len(nuget)})",
        "",
        "Direct and transitive packages of `src/NewDay.Server`, with the licence and copyright from each package.",
        "Their licence texts and notices are in",
        "[`src/NewDay.Server/THIRD-PARTY-LICENSES.txt`](src/NewDay.Server/THIRD-PARTY-LICENSES.txt), which the server",
        "image carries in `/app/licenses/`.",
        "",
        "| Package | Version | Licence | Copyright | Project |",
        "|---|---|---|---|---|",
    ]
    for r in nuget:
        lines.append(f"| {cell(r['name'])} | {r['version']} | {cell(r['licence'])} | {cell(r['copyright'])} | "
                     f"{r['url']} |")
    lines += [
        "",
        f"## Web app: npm packages ({len(npm)})",
        "",
        "Production packages of `web/` from `web/package-lock.json`, direct and transitive. Their licence texts are",
        "collected when the bundle is built, into `third-party-licenses.txt` next to the web app.",
        "",
        "| Package | Version | Licence |",
        "|---|---|---|",
    ]
    for r in npm:
        lines.append(f"| {cell(r['name'])} | {r['version']} | {cell(r['licence'])} |")
    lines += [
        "",
        f"## Test data in the repository, not shipped ({len(TEST_DATA)})",
        "",
        "Third-party files committed unmodified for the tests only. Neither container image holds them. Each is used",
        "under its own licence, whose text is next to it.",
        "",
        "| File | Version | Licence | Copyright | Source | SHA-256 | Licence text |",
        "|---|---|---|---|---|---|---|",
    ]
    for name, version, lic, holder, source, sha256, path, text in TEST_DATA:
        lines.append(f"| {name} ([`{path}`]({path})) | {version} | {lic} | {holder} | {source} | `{sha256}` | "
                     f"[`{text}`]({text}) |")
    lines.append("")
    return "\n".join(lines), nuget, bad


def main() -> int:
    mode = sys.argv[1] if len(sys.argv) > 1 else ""
    if mode not in ("generate", "check"):
        print(__doc__)
        return 2
    self_test()
    text, nuget, bad = render()
    for b in bad:
        print(f"licence not on the allowed list: {b}", file=sys.stderr)
    problems = test_data_problems()
    for p in problems:
        print(f"test data: {p}", file=sys.stderr)
    if bad or problems:
        return 1  # a licence to escalate, not a text to add; nothing is written
    licences = render_licences(nuget)
    outputs = ((OUT, text), (LICENCES_OUT, licences))
    if mode == "generate":
        for path, content in outputs:
            path.write_text(content, encoding="utf-8", newline="\n")
            print(f"wrote {path.relative_to(ROOT)}")
        return 0
    stale = False
    for path, content in outputs:
        current = path.read_text(encoding="utf-8") if path.exists() else ""
        if current != content:
            print(f"{path.relative_to(ROOT)} is out of date: run `python3 tools/third-party-notices.py generate`.",
                  file=sys.stderr)
            stale = True
    return 1 if stale else 0


if __name__ == "__main__":
    sys.exit(main())
