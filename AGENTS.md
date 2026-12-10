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
- **Ramas cortas por tarea o fase:** trabajar siempre en una rama dedicada siguiendo las convenciones `feat/<scope>`, `fix/<scope>`, `chore/<scope>` o `docs/<scope>`.
- **Prohibido trabajar, commitear o hacer `git push` directo en `main`:** antes de editar cualquier archivo, crear y cambiar a la rama correspondiente. Todo trabajo se entrega mediante commits en la rama de trabajo para su revisión vía Pull Request.
- **`git push` a ramas de trabajo:** permitido únicamente hacia la rama dedicada actual (`feat/*`, `fix/*`, `chore/*`, `docs/*`) tras verificar la compilación y pruebas en verde; prohibido hacer `git push` directo a `main` o `--force` sin autorización explícita.
- **Formato de commits:** usar estrictamente *Conventional Commits* (por ejemplo, `feat(core): ...`, `fix(host): ...`, `chore(ci): ...`, `docs(rules): ...`).
- **Verificación obligatoria antes de cada commit:** ejecutar `dotnet test` (y `dotnet build RafeStation.sln`) en verde con **0 errores y 0 warnings** antes de crear cualquier commit.
