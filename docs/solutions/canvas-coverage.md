# Canvas source can be absent in a successful comparison

A missing package was tracked only for XML apps that appeared on both sides. YAML readers collected any available source without tracking the absence of a declared source tree. An editor-state file or a valid YAML scalar could also look like a successful read with no formulas.

Check the union of app metadata names, keep the old and new sides distinct and track the missing source independently of the formula count. The XML and YAML readers share the same check for a supported top-level source structure. Keep findings from readable files. Withhold the source digest and report the affected file when part of an app has an unrecognized layout. Checks of the top-level structure cannot validate all control properties.

Reproduce with the Canvas cases in `DiffCoverageTests`, `YamlReaderTests` and `DeployReleaseTests`. If a test adds files between loads, create a new `LoadContext` for the second load. A context intentionally caches the YAML root for one read.
