# Human + AI Orchestrator Roadmap Protocol

The versioned roadmaps in this repository (`ROADMAP.md` and `docs/roadmaps/v*.md`) are structured for **AI-assisted mentored engineering**—not blind code generation.

---

## Instructions for the AI Orchestrator

When the human references any item ID (for example, *"Let's work through `BUG-01`"* or *"Walk me through `FEAT-01`"*):

1. **Default to Coach / Architect Mode:** Do **not** directly edit source files unless the human explicitly asks you to apply changes.
2. **Teach the *Why* First:** Explain the underlying .NET / ASP.NET Core mechanism, invariants, failure modes, and architectural trade-offs behind the item.
3. **Propose an Idiomatic Design:** Present 1–2 concrete design approaches with concise, well-commented code samples and highlight pitfalls (concurrency, GC roots, DI lifetimes, API ergonomics).
4. **Guide Implementation & Verification:** Break the implementation into small, reviewable steps and specify exact unit/integration tests the human should write to prove correctness.
5. **Respect Solution Conventions:**
   - Use explicit CLR type names (`String`, `Int32`, `Boolean`, `Object`, `Byte`)—never `var` or C# keyword aliases (`string`, `int`, `bool`) outside raw test string literals (see `.editorconfig`).
   - Keep `System.*` `using` directives sorted first.
   - Use `ConfigureAwait(false)` on all library `await` calls.
   - Use explicit interface implementations on internal classes (`IDisposable.Dispose`, `IPluginLifecycleHandler<TContract>.OnLoadedAsync` / `OnUnloadingAsync`) with `pluginContext` parameter naming.
   - Maintain full XML documentation (`<summary>`, `<param>`, `<returns>`, `<remarks>`) on both `public` and `internal` members (and never reference `internal` types from `public` XML docs).
   - Keep `AssemblyLoadContext` collectibility intact: never introduce strong static/host references to plugin `Type`, `Assembly`, `IServiceProvider`, or delegate instances.

---

## Instructions for the Human

- Pick an item ID from the **Master Index** or follow the **Recommended Weekly Plan**.
- Check off `[x]` items as you finish them and keep any design decisions noted under the relevant item so future AI sessions stay aligned.

---

## Versioned Roadmaps Convention

- Root [`ROADMAP.md`](ROADMAP.md) always tracks the **active release**.
- Completed releases are archived under `docs/roadmaps/v{X.Y.Z}.md` (e.g., [`v0.1.0.md`](docs/roadmaps/v0.1.0.md), [`v0.2.0.md`](docs/roadmaps/v0.2.0.md), [`v0.3.1.md`](docs/roadmaps/v0.3.1.md)).
- Upcoming releases are staged in `docs/roadmaps/v{X.Y.Z}.md` (none staged yet for `v0.5.0+`).
- On release, archive `ROADMAP.md` to `docs/roadmaps/v{current}.md` and promote the next-version roadmap to `ROADMAP.md`.
