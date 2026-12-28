#!/usr/bin/env bash
# 煙霧測試腳本共用的輸出、斷言與 curl 包裝。須先 source lib-smoke-env.sh（提供 RESOLVE）。
# fail、expect_eq 成功時呼叫的 ok() 由使用端定義（是否累計通過數各腳本不同）。

step() { echo; echo "== $1 =="; }
fail() { echo "  ✘ $1" >&2; exit 1; }
expect_eq() { [ "$2" = "$3" ] && ok "$1（$2）" || fail "$1：預期 $3，實際 $2"; }

c() { curl "${RESOLVE[@]}" "$@"; }
