# A failed assertion printed private values twice

The Action rendered the detailed Markdown and then launched the test again for annotation JSON. The input for analysis redaction did not apply to this path. The failing assertion appeared both in the public summary and the annotation. A separate discovery problem let a linked or unreadable test directory disappear behind a passing count.

The default test step now runs once. It keeps the detailed report private, checks that the v1 rows, counts and exit agree, and emits only counts, outcome categories and case positions. A missing or inconsistent report blocks the job. The CLI refuses incomplete test discovery. The two CI scripts share an input check because a pinned older CLI may still omit linked or unreadable tests. Keep an immutable checkout during the checks.

Run `ActionScriptTests`, `ActionYmlTests` and `TestCommandTests`. Include markers on both sides of a failing assertion. Check the public streams and summary, then use deliberately synthetic inputs to verify that the explicit full-detail setting still exposes the markers.
