# Implementation Route Notes and Design Handoff

## Dataverse and route caveats

- **Environment variables and connection references:** No Microsoft skill is verified to create an environment variable or a connection reference inside a solution (`model-apps`'s `create-connection-reference.js` has no solution target), so propose a maker-portal step in the plan's solution for those.
- **Business rules:** In a live run (M63) no Microsoft skill created a business rule (the Maker SDK push failed with HTTP 400), so propose a maker-portal step for one.
- **Model-driven app visibility:** Don't plan to keep a model-driven app from System Administrator, System Customizer or Environment Maker: they can open every app in the environment whatever roles the app has ([Privileges required to view and access apps](https://learn.microsoft.com/power-apps/maker/model-driven-apps/app-visibility-privileges)). Plan the app's access by the roles of the people who use it.
- **Raw Dataverse Web API header:** The Dataverse skills also show an undocumented `MSCRM.SolutionName`, so always use the documented `MSCRM.SolutionUniqueName` header and check that the component landed in the solution.

## Screen design handoff

- For a generative page, ask the user to attach a screenshot of the sketch in the page builder, which takes images.
- Pass `mockups/prototype.html` only, never an option that wasn't picked.
- Nothing guarantees that a build skill follows a sketch, so inspect the result: the plan decides what is built, and the picked sketch decides how it looks (verified in the design check of section 4).
