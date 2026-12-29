#!/usr/bin/env bash
# 核對本單新增或修改的情境確實有執行且通過（#215）：比對 merge-base(基準, HEAD)..HEAD 與 trx／Playwright JSON。
# 用法：scripts/tickets/check-scenarios.sh <比對基準> <trx|json|目錄>...
# 偵測不到：只改步驟 .cs、只改 e2e/pages 或 e2e/support、刪除的情境。
set -euo pipefail

[ $# -ge 2 ] || { echo "用法：$0 <比對基準> <trx|json|目錄>..." >&2; exit 2; }
# 核對腳本所在的 repo，不是目前目錄：併回時須執行 worktree 內的這支
ROOT=$(cd "$(dirname "$0")/../.." && pwd)

exec python3 - "$ROOT" "$@" <<'PY'
import datetime, glob, json, os, re, shlex, subprocess, sys
import xml.etree.ElementTree as ET

root, base, *args = sys.argv[1:]


def die(message):
    print(message, file=sys.stderr)
    sys.exit(1)


def git(*a):
    return subprocess.run(["git", "-C", root, "-c", "core.quotePath=false", *a],
                          capture_output=True, text=True, encoding="utf-8")


def must(*a):
    p = git(*a)
    if p.returncode:
        die(f"git {a[0]} 失敗：{p.stderr.strip()}")
    return p.stdout


if git("rev-parse", "--verify", "-q", base + "^{commit}").returncode:
    die(f"找不到比對基準：{base}")
dirty = must("status", "--porcelain", "--untracked-files=all", "--", "apps", "tests", "e2e")
if dirty:
    die("apps/、tests/、e2e/ 有未提交的變更（不在 HEAD 內會漏核對）：\n" + dirty.rstrip())
merge_base = must("merge-base", base, "HEAD").strip()
committed = int(must("log", "-1", "--format=%ct"))


def check_fresh(start, path):
    start = re.sub(r"(\.\d{6})\d+", r"\1", start).replace("Z", "+00:00")
    if datetime.datetime.fromisoformat(start).timestamp() < committed:
        die(f"結果檔是舊的（早於 HEAD commit 時間）：{path}")


def walk(suite, path):
    for spec in suite.get("specs", []):
        for test in spec["tests"]:
            yield (spec["file"], " › ".join(path + [spec["title"]])), test["status"]
    for child in suite.get("suites", []):
        yield from walk(child, path + [child["title"]])


def playwright_tests(report):
    tests = {}
    for suite in report["suites"]:
        for key, status in walk(suite, []):
            tests.setdefault(key, []).append(status)
    return tests


def norm(text):
    return "".join(c for c in text if c.isalnum()).lower()


files = []
for a in args:
    if os.path.isdir(a):
        found = sorted(glob.glob(glob.escape(a) + "/*.trx") + glob.glob(glob.escape(a) + "/*.json"))
    else:
        found = [a] if os.path.isfile(a) else []
    if not found:
        die(f"找不到結果檔：{a}")
    files += found

ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
dotnet, playwright, ran = [], {}, 0
for path in files:
    if path.endswith(".json"):
        with open(path, encoding="utf-8") as f:
            report = json.load(f)
        check_fresh(report["stats"]["startTime"], path)
        for key, statuses in playwright_tests(report).items():
            playwright.setdefault(key, []).extend(statuses)
            ran += sum(s != "skipped" for s in statuses)
        continue
    xml = ET.parse(path).getroot()
    check_fresh(xml.find("t:Times", ns).get("start"), path)
    definitions = {u.get("id"): (u.get("storage"), u.find("t:TestMethod", ns).get("className"))
                   for u in xml.findall("t:TestDefinitions/t:UnitTest", ns)}
    for result in xml.findall("t:Results/t:UnitTestResult", ns):
        storage, class_name = definitions[result.get("testId")]
        dotnet.append((os.path.basename(storage).lower().removesuffix(".dll"),
                       norm(class_name.split(".")[-1].removesuffix("Feature")),
                       result.get("testName"), result.get("outcome")))
        ran += result.get("outcome") != "NotExecuted"


def parse(path, text):
    """白名單解析 .feature：認不得的語法直接失敗，不可靜默漏掉情境。"""
    feature, shared, scenarios = "", [], {}
    tags, rule, in_rule = [], [], False
    body, section, current, quote = shared, None, None, None
    for number, raw in enumerate(text.lstrip("\ufeff").splitlines(), 1):
        line = raw.strip()
        unknown = f"{path}:{number}: 無法辨識的語法：{line}"
        if quote:
            body.append(raw)
            if line.startswith(quote):
                quote = None
            continue
        if not line:
            continue
        if line.startswith("#"):
            if re.match(r"#\s*language\s*:", line):
                die(f"{path}:{number}: 不支援 # language:（只認英文關鍵字）")
            continue
        if line.startswith("@"):
            tags.append(line)
            continue
        keyword = re.match(r"(Feature|Rule|Background|Scenario Outline|Scenario|Examples):(.*)", line)
        if keyword:
            section, title = keyword[1], keyword[2].strip()
            if section == "Feature":
                feature = title
                shared += tags + [line]
                body = shared
            elif section == "Rule":
                # Rule 名稱不列入比對（單純包一層 Rule 不算修改）；其標籤與 Background 算在底下情境
                rule, in_rule, current = tags, True, None
                body = rule
            elif section == "Background":
                body, current = rule if in_rule else shared, None
                body.append(line)
            elif section == "Examples":
                if current is None:
                    die(unknown)
                current["header"] = False
                body += tags + [line]
            else:
                current = scenarios[title] = {"outline": section != "Scenario", "rule": rule,
                                              "body": tags + [line], "rows": 0, "header": False}
                body = current["body"]
            tags = []
        elif re.match(r"(Given|When|Then|And|But|\*)(\s|$)", line) or line.startswith("|"):
            body.append(line)
            if section == "Examples" and line.startswith("|"):
                if current["header"]:
                    current["rows"] += 1
                current["header"] = True
        elif line.startswith('"""') or line.startswith("```"):
            quote = line[:3]
            body.append(raw)
        elif section not in ("Feature", "Rule") or re.match(r"[A-Za-z]+( [A-Za-z]+)*:", line):
            die(unknown)
    for s in scenarios.values():
        s["body"] = s.pop("rule") + s["body"]
    return feature, shared, scenarios


lines = []
changed = must("diff", "--name-only", "--no-renames", "--diff-filter=d", merge_base, "HEAD").splitlines()
for path in (p for p in changed if p.endswith(".feature")):
    feature, shared, now = parse(path, must("show", f"HEAD:{path}"))
    old = git("show", f"{merge_base}:{path}")
    _, old_shared, before = parse(path, old.stdout) if not old.returncode else ("", [], {})
    project = path.split("/")[1].lower()
    for name, s in now.items():
        if shared == old_shared and name in before and before[name]["body"] == s["body"]:
            continue
        hits = []
        for dll, feature_key, test_name, outcome in dotnet:
            if dll != project or feature_key != norm(feature):
                continue
            # Outline 的 testName 是「標題(欄名: "值", …)」；檢查欄名以免吃到「標題(其他字)」的情境
            matched = (test_name.startswith(name + "(") and re.match(r'\w+: "', test_name[len(name) + 1:])
                       if s["outline"] else test_name == name)
            if matched:
                hits.append((test_name, outcome))
        want = s["rows"] if s["outline"] else 1
        passed = len({n for n, o in hits if o == "Passed"})
        if any(o == "Failed" for _, o in hits):
            state = "失敗"
        elif any(o != "Passed" for _, o in hits):
            state = "略過"
        elif want == 0 or passed < want:
            state = "缺少"
        else:
            state = "通過"
        lines.append(f"{state}  {path}: {name} ({passed}/{want})")

specs = [p.removeprefix("e2e/specs/") for p in changed if p.startswith("e2e/specs/") and p.endswith(".spec.ts")]
if specs:
    # 測試標題可能來自迴圈或樣板字串，靜態解析不可靠，改問 Playwright 應有哪些測試
    command = shlex.split(os.environ.get("PLAYWRIGHT_LIST_CMD",
                                         "npx --no-install playwright test --list --reporter=json"))
    listing = subprocess.run(command + ["e2e/specs/" + s for s in specs],
                             cwd=root, capture_output=True, text=True, encoding="utf-8")
    try:
        if listing.returncode:
            raise ValueError
        listed = playwright_tests(json.loads(listing.stdout))
    except (ValueError, KeyError):
        die(f"Playwright 清單取得失敗（結束碼 {listing.returncode}）：{(listing.stderr or listing.stdout)[-600:]}")
    for spec in specs:
        keys = [k for k in listed if k[0] == spec]
        if not keys:
            lines.append(f"缺少  Playwright 清單不含改到的 spec：{spec}")
        for key in keys:
            statuses = playwright.get(key, [])
            if not statuses:
                state = "缺少"
            elif "skipped" in statuses:
                state = "略過"
            elif any(s != "expected" for s in statuses):
                state = "失敗"
            else:
                state = "通過"
            lines.append(f"{state}  {spec}: {key[1]}")

print("\n".join(lines) or "沒有新增或修改的情境")
print(f"執行數：{ran}")
if not ran:
    die("執行數為 0（檢查篩選關鍵字）")
sys.exit(1 if any(not line.startswith("通過") for line in lines) else 0)
PY
