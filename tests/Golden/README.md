# Golden files from Zmist for Mac

`mac/` holds what the Mac code produces for fixed inputs. The C# tests in
`tests/Zmist.Core.Tests/Golden/` compare Windows output against them: byte for
byte where a Mac guardrail asks for byte equality (the encoder, the Haiku
requests, the export), by content elsewhere (Soniox messages, whose key order
the Mac's encoder does not keep stable).

| File | What the Mac wrote |
|------|--------------------|
| `requests/haiku-quick.json`, `haiku-selection.json`, `haiku-warm.json`, `haiku-warm-count.json` | `ClaudeRequestEncoder` bodies of the three Haiku requests and the `count_tokens` body |
| `requests/detailed-sonnet.json`, `detailed-opus.json`, `detailed-tool-round.json` | detailed requests, and one with a tool round (thinking, tool use, tool results) |
| `prompts/*.txt`, `prompts/tools.json` | every prompt of `Prompts.swift` and `PreparationPrompts`, the transcript format, the tool definitions |
| `pricing.json` | every rate, prices of sample usages, transcription rounding, money formatting |
| `budgets.json` | every number in `Budgets.swift` (durations in milliseconds) |
| `soniox/*.json` | start requests (with, without and with a trimmed context), reconnect, ping, finalize |
| `export/simple.json`, `export/full.json` | the JSON export of the Mac's export test conversation |
| `schema.sql` | every table, index and trigger after all migrations, and the migration names |
| `encoder/*.json` | Foundation's `JSONEncoder` on control characters, empty containers, numbers and key order |

Generated from the Mac repository at commit `1fbac70`.

## How to regenerate

The Mac repository is read-only from here: work on a copy.

```
cp -R ../zmist /tmp/zmist-golden            # any folder outside both repositories
rm -rf /tmp/zmist-golden/.git
mkdir -p /tmp/zmist-golden/Packages/ZmistCore/Tests/Golden
cp tests/Golden/GoldenFilesTests.swift.txt \
   /tmp/zmist-golden/Packages/ZmistCore/Tests/Golden/GoldenFilesTests.swift
cd /tmp/zmist-golden/Packages/ZmistCore
ZMIST_GOLDEN_DIR=/tmp/golden-out swift test --filter GoldenFilesTests
```

Then copy `/tmp/golden-out/*` over `tests/Golden/mac/`, update the commit
above, and run the C# tests. A golden file that changes is a change in the
Mac's behavior: port it in the same pull request.
