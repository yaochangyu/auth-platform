# Domain Docs

How the engineering skills should consume this repo's domain documentation when exploring the codebase.

## Before exploring, read these

- **`GLOSSARY.md`** at the repo root, or
- **`GLOSSARY-MAP.md`** at the repo root if it exists: it points at one `GLOSSARY.md` per context. Read each one relevant to the topic.
- **`docs/adr/`**: read ADRs that touch the area you're about to work in. In multi-context repos, also check `src/<context>/docs/adr/` for context-scoped decisions.
- **`docs/auth-platform-guide.md`**: consolidated platform overview, 10-container topology, and 9 end-to-end use-case flows.
- **`docs/state-machines.md`**: 8 core domain state machines (12 entity lifecycles) and transition tables aligned with current code.
- **`docs/specs/`**: OpenAPI 3.0 specs (`*-v1.yaml`), consolidated API scenarios (`api-scenarios.md`), and feature specifications (`*.md`). *(Note: `docs/auth-platform-spec-guide.html` and `docs/specs/auth-platform-all-v1.yaml` are generated artifacts via `npm run docs:build`; edit Markdown/YAML sources and rebuild rather than editing outputs directly.)*

If any of these files don't exist, **proceed silently**. Don't flag their absence; don't suggest creating them upfront. The `/domain-modeling` skill (reached via `/grill-with-docs` and `/improve-codebase-architecture`) creates them lazily when terms or decisions actually get resolved.

## File structure

Single-context repo (most repos):

```
/
├── GLOSSARY.md
├── docs/
│   ├── auth-platform-guide.md
│   ├── state-machines.md
│   ├── adr/
│   │   └── ...
│   └── specs/
│       ├── *-v1.yaml
│       └── api-scenarios.md
└── apps/
```

Multi-context repo (presence of `GLOSSARY-MAP.md` at the root):

```
/
├── GLOSSARY-MAP.md
├── docs/adr/                          ← system-wide decisions
└── src/
    ├── ordering/
    │   ├── GLOSSARY.md
    │   └── docs/adr/                  ← context-specific decisions
    └── billing/
        ├── GLOSSARY.md
        └── docs/adr/
```

## Use the glossary's vocabulary

When your output names a domain concept (in an issue title, a refactor proposal, a hypothesis, a test name), use the term as defined in `GLOSSARY.md`. Don't drift to synonyms the glossary explicitly avoids.

If the concept you need isn't in the glossary yet, that's a signal: either you're inventing language the project doesn't use (reconsider) or there's a real gap (note it for `/domain-modeling`).

## Flag ADR conflicts

If your output contradicts an existing ADR, surface it explicitly rather than silently overriding:

> _Contradicts ADR-0007 (event-sourced orders), but worth reopening because…_
