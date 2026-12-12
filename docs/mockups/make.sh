#!/bin/sh
# Mockup only: puts the base icons the screens use into each page, then shoots 375 and 1440 px, light and dark (agent-rules tools/shoot.cjs).
cd "$(dirname "$0")" || exit 1
ICONS=../../../base/src/Base.Ui/Kit/icons.svg
for s in overview ask waking; do
  ids=$(grep -o 'href="#[a-z-]*"' "$s.src.html" | sort -u | sed 's/href="#\(.*\)"/\1/')
  { cat head.part; echo '<svg class="sprite" width="0" height="0" aria-hidden="true">'
    for i in $ids; do grep "<symbol id=\"$i\"" "$ICONS"; done
    echo '</svg>'; cat "$s.src.html"; echo '</body></html>'; } > "$s.html"
  PLAYWRIGHT_CORE=${PLAYWRIGHT_CORE:-$HOME/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright-core} nice -n 10 node ../../../agent-rules/tools/shoot.cjs "$s.html" "shots/$s"
done
