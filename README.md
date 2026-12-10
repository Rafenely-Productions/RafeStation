# RafeStation

Centro de comando modular multiplataforma de **RafeStudios** construido sobre **.NET 11**, **Clean Architecture**, **ASP.NET Core SignalR**, **.NET MAUI Blazor Hybrid** y [`Rafenely.UI.Foundation`](../Rafenely.UI.Foundation/src/Rafenely.UI.Foundation/Rafenely.UI.Foundation.csproj).

Diseñado para administrar nodos remotos (Ubuntu 24/7, MacBook Air), orquestar agentes de IA (`agy acp` de Antigravity, extensible a otros CLIs), operar terminales remotas e interactuar con el asistente **RafenIA**.

## Arquitectura de la Solución

```text
RafeStation/
├── RafeStation.sln
├── RafeStation.Contracts/   # DTOs y contratos compartidos (net11.0, 0 NuGet externos)
├── RafeStation.Core/        # Dominio, interfaces y lógica pura (net11.0, solo referencia Contracts)
├── RafeStation.Host/        # Servicio ASP.NET Core mínimo para SignalR Hub (net11.0)
├── RafeStation.App/         # Cliente .NET MAUI Blazor Hybrid sobre Rafenely.UI.Foundation
├── RafeStation.Tests/       # Pruebas xUnit, NSubstitute, bUnit e integración SignalR (net11.0)
├── .agent/rules/architecture.md
└── AGENTS.md
```

### Reglas clave de Clean Architecture
- `RafeStation.Contracts` y `RafeStation.Core` tienen **cero** paquetes NuGet externos.
- `RafeStation.Contracts` no referencia ningún proyecto; `RafeStation.Core` únicamente referencia `RafeStation.Contracts`.
- `RafeStation.App` reutiliza el shell (`RafenelyMainLayout`) y sistema de diseño de `Rafenely.UI.Foundation` referenciado por ruta relativa (`../Rafenely.UI.Foundation/src/Rafenely.UI.Foundation/Rafenely.UI.Foundation.csproj`).

## Targets de Compilación (.NET 11)

- **Proyectos base (`Contracts`, `Core`, `Host`, `Tests`):** `net11.0`
- **`RafeStation.App`:**
  - `net11.0-maccatalyst`
  - `net11.0-windows10.0.19041.0` (en Windows)
  - `net11.0-android` (opt-in explícito con `-p:IncludeAndroidTarget=true`)

## Requisitos previos

- `.NET 11 SDK` (`11.0.100+`) con el workload de MAUI correspondiente (`maui-maccatalyst`, `maui-windows` o `maui-android` según plataforma).
- Repositorio hermano `Rafenely.UI.Foundation` ubicado en `../Rafenely.UI.Foundation`.

## Compilación y Pruebas

```bash
# Compilar toda la solución (0 errores, 0 warnings)
dotnet build RafeStation.sln

# Ejecutar la suite de pruebas
dotnet test RafeStation.sln

# Incluir target Android explícitamente (opt-in)
dotnet build RafeStation.App/RafeStation.App.csproj -p:IncludeAndroidTarget=true
```
