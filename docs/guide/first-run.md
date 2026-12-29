# First run

> Draft. `thalmesh setup` is *(planned)*; the questions follow the install profile of the generic-core plan.

The installer starts `thalmesh setup` for you. You can run it again any time; it shows your current answers as defaults.

```sh
thalmesh setup
```

## The questions

| Question | Default | What it decides |
|---|---|---|
| Your name and pronouns | the user, they/them | how agents refer to you in messages |
| One computer or several? | this computer only | local-only mode needs no server; several computers join one mesh later |
| Assistant | off | a long-running assistant that watches your agents and talks to you; name and persona are yours to pick |
| Zones | one zone | separate areas, for example work and private, that never see each other's files or messages |
| Managers | one, named after you pick | a manager is a long-running agent that takes care of a set of projects and starts helpers |
| Personal layer | none | a git repository with your personas, prompts and policies, pinned to a tag or commit |

Setup writes your answers to `~/.config/thalmesh/install.yaml`, joins this computer to your mesh (pairing), then
installs the background agents (LaunchAgents on macOS, systemd user units on Linux), and ends with `thalmesh doctor`.
The agents are installed only after pairing: the node agent refuses to start as a service on a computer that is not
paired yet.

## Check that it works

```sh
thalmesh doctor
```

Every line should say `ok`. A `FAIL` line names what is missing and the command that fixes it.

Then open your first manager:

```sh
thalmesh open
```

A terminal tab starts with your manager. Ask it for something small, for example "list the repositories in
~/projects". When it answers, the setup works.

## Bring your own personal layer

If you keep personas, prompts or company rules in a git repository, point setup at it:

```sh
thalmesh setup --personal-layer https://github.com/you/thalmesh-personal --ref v3
```

The layer is pinned to the tag or commit you name and only changes when you name a new one. To try a newer one for a
single session without switching: `thalmesh open --try-layer-ref main`.
