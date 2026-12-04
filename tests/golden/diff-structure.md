## PowerOps diff

**StructureSample 1.0.0.0 → StructureSample 1.1.0.0**

26 changes (9 added, 9 removed, 8 changed)

**Not compared:**

- table 'stx\_Shell': metadata not read in the new version: missing EntityInfo
- form '00000000-0000-0000-0000-000000000025': not read in the new version: unreadable XML
- WebResources/: 1 file not compared by diff

- `removed-component`: A managed upgrade deletes components that are no longer in the new version.

| Change | Component | Name | Detail | Risk |
|---|---|---|---|---|
| changed | solution | version | 1.0.0.0 → 1.1.0.0 |  |
| added | rootComponent | 1:stx\_extra |  |  |
| removed | rootComponent | 1:stx\_legacy |  | `removed-component` |
| added | table | stx\_Extra |  |  |
| removed | table | stx\_Legacy |  | `removed-component` |
| changed | column | stx\_Item.stx\_name | required: none → required |  |
| added | column | stx\_Item.stx\_notes |  |  |
| removed | column | stx\_Item.stx\_oldcode |  | `removed-component` |
| changed | column | stx\_Item.stx\_quantity | type: nvarchar → int |  |
| changed | relationship | stx\_category\_stx\_item | definition changed |  |
| added | relationship | stx\_extra\_stx\_item |  |  |
| removed | relationship | stx\_legacy\_stx\_item |  | `removed-component` |
| removed | role | Legacy Reviewer (00000000-0000-0000-0000-000000000012) |  | `removed-component` |
| added | role | Item Approver (00000000-0000-0000-0000-000000000013) |  |  |
| removed | rolePrivilege | Item Clerk (00000000-0000-0000-0000-000000000011/prvDeletestx\_item) |  |  |
| changed | rolePrivilege | Item Clerk (00000000-0000-0000-0000-000000000011/prvReadstx\_item) | level: Basic → Global |  |
| added | rolePrivilege | Item Clerk (00000000-0000-0000-0000-000000000011/prvWritestx\_item) |  |  |
| changed | form | stx\_Item main (00000000-0000-0000-0000-000000000021) | definition changed |  |
| removed | form | stx\_Item quick (00000000-0000-0000-0000-000000000022) |  | `removed-component` |
| added | form | stx\_Item card (00000000-0000-0000-0000-000000000023) |  |  |
| changed | view | stx\_Item: Active Items (00000000-0000-0000-0000-000000000031) | definition changed |  |
| removed | view | stx\_Item: Archived Items (00000000-0000-0000-0000-000000000032) |  | `removed-component` |
| added | view | stx\_Item: Open Items (00000000-0000-0000-0000-000000000033) |  |  |
| removed | appModule | stx\_LegacyApp |  | `removed-component` |
| changed | appModule | stx\_OperationsApp | roles: +00000000-0000-0000-0000-000000000013, -00000000-0000-0000-0000-000000000012; definition chan… |  |
| added | appModule | stx\_PortalApp |  |  |
