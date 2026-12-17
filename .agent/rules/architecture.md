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

### Permitido para el agente
1. **Ramas de trabajo:** Antes de editar archivos, verificar que `main` esté actualizada y crear una rama corta con prefijo semántico (`feat/<scope>`, `fix/<scope>`, `chore/<scope>`, `docs/<scope>`).
2. **Commits locales:** Usar *Conventional Commits* únicamente tras validar `dotnet build --configuration Release -warnaserror` y `dotnet test` con 0 errores y 0 warnings.
3. **Publicación de rama:** Hacer `git push -u origin <rama-de-trabajo>` únicamente sobre la rama dedicada de la tarea actual.
4. **Creación de Pull Request:** Abrir el PR hacia `main` usando GitHub CLI (`gh pr create --base main --title "<tipo>(<scope>): <resumen>" --body-file ...`) siguiendo la estructura de `.github/pull_request_template.md`, incluyendo resumen de cambios por capa y evidencia exacta de `dotnet build` / `dotnet test`.
   - Si el cambio se detuvo por bloqueo o requiere revisión intermedia, abrirlo obligatoriamente con `--draft`.
   - Si ya existe un PR abierto para la rama actual, solo hacer `git push` de los nuevos commits y actualizar el resumen con `gh pr edit` si cambió el alcance.
5. **Entrega:** Al crear el PR, devolver al desarrollador la URL directa del PR y detenerse.

### Prohibido terminantemente para el agente
- Nunca trabajar, commitear ni hacer `git push` directo sobre `main`.
- Nunca usar `git push --force` ni `git push --force-with-lease` sin autorización explícita.
- Nunca ejecutar `gh pr merge`, aprobar PRs ni modificar reglas de protección de ramas.