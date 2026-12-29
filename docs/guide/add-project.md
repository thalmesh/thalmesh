# Add a project

> Draft. `thalmesh project add` is *(planned)*.

A project is a folder that holds notes for one piece of work and names the repositories it uses. Managers start their
helpers inside a project, and helpers get their own git worktree there, so they never edit your checkout.

```sh
thalmesh project add my-feature --repo ~/projects/my-app
```

This creates a project folder named `my-feature` with:

- `work_repositories.json`: the repositories the project may touch;
- a notes file the agents read and update.

Add more repositories later with `thalmesh project add-repo my-feature ~/projects/other`.

## Hand it to a manager

From a manager tab, say: "work on my-feature: <what you want>". The manager starts a helper in the project folder and
reports back when a step is done or needs your decision.

## What agents may do in a project

By default, helpers may edit files and run tests in their worktree. Pushing, opening pull requests and merging need
your OK, which you give per repository:

```sh
thalmesh grant pr-open --repos you/my-app
```

A new repository's own agent settings (its `CLAUDE.md`, skills or hooks) load only after you
[trust the project](trust-project.md).
