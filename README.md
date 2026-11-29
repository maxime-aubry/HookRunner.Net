# HookRunner.Net
Hook runner for .NET projects.

HookRunner targets .NET 11 and contains four class libraries:
Domain, Application, Infrastructure, and Cli. A consumer executable defines its
own hooks and uses HookRunner.Cli to receive Codex or Claude events and run one hook in
an isolated child process. See the [consumer guide](docs/consumer.md).

Strict process containment currently supports Windows Job Objects and Linux
with a delegated cgroup v2 hierarchy. Native hook execution on macOS is refused
with code `2` until a verified strict backend is available; it is not claimed
as supported execution. See the [platform prerequisites](docs/consumer.md).

See [contribution instructions](CONTRIBUTING.md), [CI documentation](docs/ci.md),
and [architecture decisions](docs/adr/).

The [technical documentation](docs/technical/README.md) describes the source
layout and current implementation. Method contracts are documented directly
in the C# sources with XML comments.

See [Architecture de HookRunner](docs/architecture.md) for the complete project
design, business rules, execution contracts, configuration, and validation
criteria. Domain vocabulary is defined in [GLOSSARY.md](GLOSSARY.md).

See [CONTRIBUTING.md](CONTRIBUTING.md) for branch naming and local hook setup.
