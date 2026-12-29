# Declared components can be missing from a readable export

A manifest-only workflow used to leave inventory incomplete while analysis called the references unused and comparison treated the component as removed. A trimmed Canvas app had the same problem. ALM Makers provides two real examples in the fixture notice.

Check declarations against loaded workflow IDs and app names. Missing metadata, an unreadable workflow category and a missing cloud-flow definition are separate gaps. A supplied classic workflow or business rule can legitimately have no cloud-flow body. A named JSON file missing on disk still stops reading.

Test an omission by keeping the root component and removing its files. For an actual removal drop the files and the root entry. Verify both comparison directions, skipped rules, inventory and a refusal by the guarded offline deployment fixture. Use the cases in `ComponentCoverageTests` and `DeployReleaseTests`.
