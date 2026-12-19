# Mauren.Extensions.Plugins — Engineering Roadmap & Refactoring Guide

> **Repository Baseline (as of `v0.3.2` patch on `v0.4.0` branch)**
> - **Branch:** `main`
> - **Target Release:** `v0.4.0` (current package version: `0.3.2`) | **TFM:** `net10.0;net11.0` (`AspNetCore`, `Debugging`: `net11.0`) | **Build:** Clean (0 warnings) | **Tests:** 154 / 154 passing
> - **Packages:** `Mauren.Extensions.Plugins.Abstractions`, `Mauren.Extensions.Plugins`, `Mauren.Extensions.Plugins.Hosting`, `Mauren.Extensions.Plugins.AspNetCore`, `Mauren.Extensions.Plugins.Debugging`
>
> **Versioned Roadmaps Convention:** Root `ROADMAP.md` tracks the active release (`v0.4.0`). Past releases: [`v0.1.0`](docs/roadmaps/v0.1.0.md), [`v0.2.0`](docs/roadmaps/v0.2.0.md), [`v0.3.1`](docs/roadmaps/v0.3.1.md). On release of `v0.4.0`, archive this file to `docs/roadmaps/v0.4.0.md` and promote the next staged roadmap from `docs/roadmaps/` to `ROADMAP.md`.

---

> **Workflow Protocol:** See [`PROTOCOL.md`](PROTOCOL.md) for how to use this roadmap with an AI orchestrator.

---

## Recommended Weekly Plan (Dependency-Ordered)

1. [ ] **Phase 1 — Feature Design & Implementation:**
   - [ ] `FEAT-02` (Dynamic authorization policies & optional handlers)

```mermaid
flowchart TD
    classDef done fill:#1e4620,stroke:#4caf50,color:#e8f5e9
    classDef todo fill:#1f2937,stroke:#60a5fa,color:#f3f4f6
    classDef optional fill:#2d2638,stroke:#a78bfa,color:#f3e8ff,stroke-dasharray: 4 3

    subgraph P1["Phase 1 — Planned Features"]
        FEAT02["FEAT-02: Plugin-defined auth policies & handlers"]:::todo
    end
```

---

## Master Index

| ID | Priority | Status | Area / Package | Summary |
| :--- | :---: | :---: | :--- | :--- |
| `FEAT-02` | **P2** | [ ] | `AspNetCore` | **Step 4 — Plugin-Defined Authorization Policies & Handlers** |

---

## 1. Bugs & Correctness Defects

*No active items tracked yet.*

---

## 2. Concurrency, Lifecycle & Clean-Unload Hardening

*No active items tracked yet.*

---

## 3. Architecture, Project Structure, Namespacing & API Consistency

*No active items tracked yet.*

---

## 4. Performance & Allocation Optimizations

*No active items tracked yet.*

---

## 5. Planned Feature Initiatives

### [ ] `FEAT-02` (`P2`) — Step 4: Plugin-Defined Authorization Policies & Handlers
- **Origin:** Deferred from `v0.3.0` / `v0.3.1` ([`docs/roadmaps/v0.3.1.md`](docs/roadmaps/v0.3.1.md)).
- **Target Package:** `Mauren.Extensions.Plugins.AspNetCore`
- **Goal:**
  Allow plugins to contribute dynamic ASP.NET Core authorization policies and handlers without rooting plugin `AssemblyLoadContext`s in host singletons.
- **Estimated Scope:**
  - **Policies-only:** ~300–400 lines (production + tests)
  - **Full policies + handlers:** ~700–1,000 lines (~450–650 production, ~250–350 tests)
- **Architectural Design Direction & Learning Topics:**
  - Collision strategy: `HostWins` (default — prevents plugins from weakening host policies), `Namespace` (`{AssemblyName}:{Policy}`), or `Throw`.
  - Policy discovery: read plugin `IOptions<AuthorizationOptions>` on `OnLoadedAsync` and remove all plugin-owned policies on `OnUnloadingAsync`.
  - Handler dispatch (if included): register a single host `IAuthorizationHandler` that resolves active plugin handlers per-request from the active plugin scope rather than registering plugin handler instances as host singletons.
  - Evaluate whether demand warrants the complexity vs requiring shared host policies.
- **Acceptance Criteria:**
  - Host policies always take precedence under default collision rules.
  - Unloading a plugin removes its contributed policies immediately.
  - Collectible-ALC `WeakReference` GC test proves neither policies nor handlers keep the plugin ALC rooted.

---

## 6. Testing & Verification Gaps

*No active items tracked yet.*

---

## 7. Code Style, Tooling & CI/CD Polish

*No active items tracked yet.*

---

## 8. Completed Milestones (Archive)

<details>
<summary><strong>Prior Releases (click to expand)</strong></summary>

- [x] **v0.3.2** — Interactive Server `RootTypeCache` / `ComponentParametersTypeCache` synchronization on plugin load/unload, `EventArgsTypeCache` & `BindConverter+FormatterDelegateCache` eviction in `BlazorStaticCacheEvictor`, `PluginComponentPropertyActivator` double-wrapping fix, and `ConditionalWeakTable<AssemblyLoadContext, IServiceProvider>` tracking for lazily loaded secondary plugin assemblies (`154 / 154` tests passing).
- [x] **v0.3.0 – v0.3.1** — See [`docs/roadmaps/v0.3.1.md`](docs/roadmaps/v0.3.1.md) (ASP.NET Core integration, isolation/lifecycle hardening, dynamic static assets, `Debugging` package, `v0.3.1` patch & CI fixes).
- [x] **v0.2.0** — See [`docs/roadmaps/v0.2.0.md`](docs/roadmaps/v0.2.0.md) (Dynamic Razor component routing, canonical restructure, unit tests, CI/CD overhaul).
- [x] **v0.1.0** — See [`docs/roadmaps/v0.1.0.md`](docs/roadmaps/v0.1.0.md) (Core engine, `IPluginLoader`, hosting, `IFileProvider` migration).

</details>
