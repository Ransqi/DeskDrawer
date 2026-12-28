#!/usr/bin/env bash
# 构建并运行验证脚本；构建失败时不运行测试。
# 用法：tools/test.sh [测试名,逗号分隔]   不传则跑全部
set -u
cd "$(dirname "$0")/.." || exit 1
mkdir -p tools/out
if ! dotnet build -c Debug -nologo -v q > tools/out/build.log 2>&1; then
  grep -E "error|warning" tools/out/build.log | sort -u | head -n 20
  echo "构建失败，未运行测试"
  exit 1
fi
if grep -qE "warning" tools/out/build.log; then
  grep -E "warning" tools/out/build.log | sort -u | head -n 20
fi
echo "构建成功"
if ! dotnet run --file tools/snapcheck.cs; then
  echo "snapcheck 失败，未运行测试"
  exit 1
fi
if ! dotnet run --file tools/labelcheck.cs; then
  echo "labelcheck 失败，未运行测试"
  exit 1
fi
if ! dotnet run --file tools/todocheck.cs; then
  echo "todocheck 失败，未运行测试"
  exit 1
fi
if [ $# -gt 0 ]; then
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/verify.ps1 -Tests "$1" 2>&1 | grep -vE '^\s+at |^\s*\+[A-Za-z]'
else
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/verify.ps1 2>&1 | grep -vE '^\s+at |^\s*\+[A-Za-z]'
fi
echo "--- 应用日志中的错误 ---"
grep -E "ERROR" tools/out/data/log.txt 2>/dev/null | head -n 20
