# RafeStation — Reglas Estrictas de Arquitectura

## 1. Runtime y Multi-Targeting (.NET 11)
- Todos los proyectos deben ejecutarse sobre **.NET 11** con `<Nullable>enable</Nullable>` e `<ImplicitUsings>enable</ImplicitUsings>`.
- `RafeStation.Contracts`, `RafeStation.Core`, `RafeStation.Host` y `RafeStation.Tests` apuntan a `net11.0`.
- `RafeStation.App` apunta a:
  - `net11.0-maccatalyst`
  - `net11.0-windows10.0.19041.0` (condicionado a entorno Windows)
  - `net11.0-android` **exclusivamente como opt-in** mediante `-p:IncludeAndroidTarget=true`

## 2. Grafo de Dependencias (Clean Architecture)
```text
RafeStation.Contracts   (0 NuGet externos, 0 ProjectReference)
        ▲
RafeStation.Core        (0 NuGet externos, solo referencia RafeStation.Contracts)
        ▲
   ┌────┴──────────────────────────────┐
   │                                   │
RafeStation.Host                RafeStation.App
(ASP.NET Core + SignalR)        (.NET MAUI Blazor Hybrid)
                                       │
                                       ▼
                     ../Rafenely.UI.Foundation/src/Rafenely.UI.Foundation/
                       Rafenely.UI.Foundation.csproj (ruta relativa obligatoria)
```

### Restricciones No Negociables
- **Prohibido** añadir paquetes NuGet externos a `RafeStation.Contracts` o `RafeStation.Core`.
- **Prohibido** que `RafeStation.Contracts` referencie cualquier proyecto de la solución.
- **Prohibido** que `RafeStation.Core` referencie cualquier proyecto distinto de `RafeStation.Contracts`.
- **Prohibido** acoplar `RafeStation.Core` a ASP.NET Core, SignalR, `Microsoft.Maui.*` o detalles de transporte/UI.
- **Obligatorio** referenciar `Rafenely.UI.Foundation` desde `RafeStation.App` mediante la ruta relativa `../Rafenely.UI.Foundation/src/Rafenely.UI.Foundation/Rafenely.UI.Foundation.csproj` (nunca rutas absolutas).
- **Prohibido** conservar código o assets de plantillas demo (`Counter`, `Weather`, `MainLayout` duplicado, `Bootstrap`) en `RafeStation.App`.

## 3. Pruebas y Verificación
- `RafeStation.Tests` utiliza `xUnit`, `NSubstitute`, `bUnit` y `Microsoft.AspNetCore.SignalR.Client`.
- Toda compilación (`dotnet build RafeStation.sln`) y ejecución de pruebas (`dotnet test RafeStation.sln`) debe concluir con **0 errores y 0 warnings**.

## 4. Regla de Parada
- Si un error de compilación se repite **2 veces**, **detenerse y reportar** la causa exacta y los detalles del fallo antes de realizar más intentos.

## Git & PR Workflow
- **Ramas cortas por tarea o fase:** crear siempre una rama dedicada siguiendo `feat/<scope>`, `fix/<scope>`, `chore/<scope>` o `docs/<scope>`.
- **Prohibido trabajar, commitear o hacer `git push` directo en `main`:** todo cambio debe vivir en una rama de trabajo dedicada para revisión vía Pull Request.
- **`git push` a ramas de trabajo:** permitido únicamente hacia la rama dedicada actual (`feat/*`, `fix/*`, `chore/*`, `docs/*`) tras verificar `dotnet test` en verde; prohibido hacer `git push` directo a `main` o `--force` sin autorización explícita.
- **Formato de commits:** seguir estrictamente *Conventional Commits* (`type(scope): description`).
- **Verificación obligatoria antes de cada commit:** `dotnet test` debe terminar en verde con **0 errores y 0 warnings** antes de commitear.
