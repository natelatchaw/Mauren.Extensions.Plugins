# Mauren.Extensions.Plugins

<strong>Mauren.Extensions.Plugins</strong> provides a robust, extensible engine for building pluggable .NET applications.

Key Features:
- <strong>Context Isolation</strong>: Safely load and unload plugin assemblies on the fly using standard <code>AssemblyLoadContext</code> mechanics.
- <strong>Child Dependency Injection</strong>: Automatically generate isolated <code>IServiceProvider</code> scopes for plugins while selectively propagating host-level services.
- <strong>Native Hosting Integration</strong>: Automatically discover and orchestrate <code>IHostedService</code> background workers bundled within plugins.
- <strong>Dynamic ASP.NET Core Endpoints</strong>: Automatically register and remove plugin HTTP endpoints as plugins load and unload.
- <strong>Contract-First Design</strong>: Fully decoupled abstraction layers ensure your host applications and plugin authors never tightly couple to the loading engine.

## Packages

| Package | Description |
| --- | --- |
| [Mauren.Extensions.Plugins.Abstractions](src/Mauren.Extensions.Plugins.Abstractions/README.md) | Core contracts and lifecycle interfaces. |
| [Mauren.Extensions.Plugins](src/Mauren.Extensions.Plugins/README.md) | Default plugin loader, isolated load contexts, and child DI container engine. |
| [Mauren.Extensions.Plugins.Hosting](src/Mauren.Extensions.Plugins.Hosting/README.md) | Generic Host integration for running plugin `IHostedService`s. |
| [Mauren.Extensions.Plugins.Endpoints](src/Mauren.Extensions.Plugins.Endpoints/README.md) | ASP.NET Core integration for dynamic plugin endpoints. |
