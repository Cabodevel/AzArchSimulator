# Seguridad

## Comunicar una vulnerabilidad

No abras una incidencia pública. Usa **Security > Report a vulnerability** en este repositorio e incluye los pasos para reproducirla, la versión (commit) y el impacto. Es un proyecto personal: se atiende en cuanto se puede, sin plazo garantizado. Solo se corrige la rama `main`.

## Qué conviene saber

- **La web local** escucha solo en `127.0.0.1` y rechaza peticiones de otras páginas. No la expongas a la red: no tiene inicio de sesión.
- **La web en Azure** exige iniciar sesión con Entra ID y guarda los proyectos de cada usuario por separado.
- **Los modelos de IA** reciben tu diseño, los textos de tus notas y el documento que adjuntes. El Asistente indica a quién se envían antes de hacerlo.
- **Los documentos y las notas** se tratan como datos no fiables. Aun así, revisa toda propuesta antes de aplicarla.
- **El veredicto** evalúa el diseño que declaras, no un despliegue real, y no sustituye una auditoría.
