# RafeStation — Reglas del Repositorio

## Visión del Proyecto
**RafeStation** es el centro de comando modular multiplataforma de **RafeStudios** para orquestar y supervisar nodos remotos (Ubuntu 24/7, MacBook Air), agentes IA (`agy acp` de Antigravity, extensible a otros CLIs), terminal remota y el asistente **RafenIA**, construido sobre **Clean Architecture**, **principios SOLID**, **ASP.NET Core SignalR** y **.NET MAUI Blazor Hybrid** encima de `Rafenely.UI.Foundation`.

## Stack y Targets (.NET 11)
- **Runtime:** `.NET 11` (`Nullable: enable`, `ImplicitUsings: enable`).
- **Targets soportados:**
  - Librerías, Host y Pruebas: `net11.0`.
  - `RafeStation.App` (.NET MAUI Blazor Hybrid):
    - `net11.0-maccatalyst` (por defecto en macOS).
    - `net11.0-windows10.0.19041.0` (en Windows).
    - `net11.0-android` como **opt-in** mediante `-p:IncludeAndroidTarget=true`.

## Fronteras Estrictas de Clean Architecture
1. **`RafeStation.Contracts` (`net11.0`):**
   - Contiene exclusivamente DTOs, contratos de mensajes SignalR y tipos compartidos.
   - **Cero** paquetes NuGet externos.
   - **Cero** referencias a otros proyectos de la solución.
2. **`RafeStation.Core` (`net11.0`):**
   - Contiene modelos de dominio, puertos/interfaces y casos de uso siguiendo principios SOLID.
   - **Cero** paquetes NuGet externos.
   - **Única** referencia permitida: `RafeStation.Contracts`. Prohibido referenciar cualquier otro proyecto de la solución o dependencias de infraestructura/UI.
3. **`RafeStation.Host` (`net11.0`):**
   - Servicio ASP.NET Core mínimo para exponer SignalR Hubs, adaptadores de infraestructura y ejecución de agentes/comandos.
   - Referencia `RafeStation.Contracts` y `RafeStation.Core`.
4. **`RafeStation.App` (.NET MAUI Blazor Hybrid):**
   - Capa de presentación modular sin plantillas demo (`Counter`, `Weather`, `MainLayout` propio ni Bootstrap).
   - Usa el shell compartido `RafenelyMainLayout` y tokens CSS de `Rafenely.UI.Foundation`.
   - Referencia `RafeStation.Contracts`, `RafeStation.Core` y la librería compartida por **ruta relativa**:
     `../Rafenely.UI.Foundation/src/Rafenely.UI.Foundation/Rafenely.UI.Foundation.csproj`.
5. **`RafeStation.Tests` (`net11.0`):**
   - Suite de pruebas unitarias, de componentes y de integración con `xUnit`, `NSubstitute`, `bUnit` y `Microsoft.AspNetCore.SignalR.Client`.

## Estándares de Código y Calidad
- Aplicar principios **SOLID** y separación clara de responsabilidades; preferir abstracciones en `RafeStation.Core` e implementaciones concretas en `RafeStation.Host` o `RafeStation.App`.
- Mantener **0 errores y 0 warnings** (incluidos warnings de nulabilidad `CS86xx`) en toda la solución.
- Documentar interfaces y contratos públicos con comentarios XML (`/// <summary>`).
- No introducir frameworks CSS de terceros (como Bootstrap); basar la UI en `Rafenely.UI.Foundation` y CSS aislado por componente (`*.razor.css`).

## Flujo del Agente y Regla de Parada
- Ignorar siempre `bin/`, `obj/`, `.vs/` y `.git/`.
- Ejecutar `dotnet build RafeStation.sln` y `dotnet test RafeStation.sln` al finalizar cada fase o cambio estructural verificando **0 errores y 0 warnings**.
- **Regla de parada:** si un error de compilación o restauración se repite **2 veces**, detenerse de inmediato, reportar el error exacto con su contexto y esperar instrucciones en lugar de iterar a ciegas.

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