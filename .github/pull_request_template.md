## Resumen
<!-- Describe brevemente el objetivo del cambio y el problema que resuelve. -->

## Cambios por capa
- [ ] `RafeStation.Contracts` — DTOs y contratos compartidos
- [ ] `RafeStation.Core` — Dominio, abstracciones y casos de uso
- [ ] `RafeStation.Host` — SignalR Hubs e infraestructura
- [ ] `RafeStation.App` — UI (.NET MAUI Blazor Hybrid sobre `Rafenely.UI.Foundation`)
- [ ] `RafeStation.Tests` — Pruebas unitarias, de componentes o integración
- [ ] CI / Documentación / Reglas

## Checklist de pruebas y Clean Architecture
- [ ] `dotnet build RafeStation.sln` finaliza con **0 errores y 0 warnings**.
- [ ] `dotnet test RafeStation.sln` finaliza en verde con **0 errores y 0 warnings**.
- [ ] `RafeStation.Contracts` mantiene **0** paquetes NuGet externos y **0** referencias de proyecto.
- [ ] `RafeStation.Core` mantiene **0** paquetes NuGet externos y referencia únicamente a `RafeStation.Contracts`.
- [ ] Interfaces y contratos públicos documentados con comentarios XML (`/// <summary>`).
- [ ] Sin cambios directos sobre `main`; commits siguiendo *Conventional Commits*.
