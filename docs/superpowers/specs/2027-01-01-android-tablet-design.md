# ArchSimulator en tablets Android

Estado: enfoque y diseño aprobados por el usuario el 2027-01-01.

## Intención

Usar ArchSimulator, la misma aplicación, en una tablet Android sin depender de un servidor, y poder llevar el diagrama al PC para seguir allí.

## Objetivos

- Dibujar, trazar, validar y exportar en la tablet, sin conexión.
- Editar cómodamente con el dedo, en horizontal y en vertical.
- Pasar un diagrama de la tablet al PC y al revés, sin perder nada.

## Fuera de alcance

- Servidor, cuentas y sincronización automática («por el momento», según el usuario).
- Compilar Bicep o Terraform y simular contra Azure. Generar y compartir el código sí funciona.
- IA en la tablet (decisión propuesta y aceptada con el diseño).
- Google Play, iOS y un diseño específico para teléfonos.

## No debe pasar

- Que Android sea otra aplicación: es el mismo repositorio, el mismo proyecto MAUI y el mismo código compartido (requisito del usuario).
- Que cambie el comportamiento con ratón y teclado en Windows o en la web.
- Que aparezcan botones que en Android no pueden funcionar.
- Que un segundo dedo deje un elemento movido a medias.

## Enfoques

1. **App Android con el proyecto MAUI actual (elegido).** Reutiliza la interfaz y el motor, y funciona sin conexión. Hay que adaptar gestos, paneles y archivos.
2. **Web desde la tablet.** No requiere instalar nada, pero exige desplegarla y tener conexión.
3. **App conectada a un servidor.** Daría IA y proyectos compartidos, pero es mucho más trabajo y el usuario no quiere servidor ahora.

## Diseño

### Gestos

- Un dedo sobre el fondo mueve la vista; sobre un elemento, lo arrastra.
- Dos dedos amplían y desplazan. Si había un arrastre en marcha, se deshace.
- Una pulsación larga sin mover abre el menú contextual.
- Un botón «Elegir varios» hace lo mismo que `Ctrl`: toque a toque o con un recuadro.
- Las zonas sensibles de puertos, bordes y tiradores crecen cuando el puntero es un dedo. El lápiz y el ratón mantienen la precisión actual.

### Pantalla

- Horizontal: paleta plegable y un panel lateral.
- Vertical: la paleta y el panel se abren sobre el diagrama, de uno en uno, y se cierran con un botón visible.
- Los botones miden al menos 44 px con puntero táctil.
- La interfaz respeta las barras del sistema y el teclado en pantalla. El botón Atrás cierra lo que esté abierto antes de salir.

### Archivos

- Los proyectos y borradores se guardan en la carpeta privada de la app.
- Toda exportación (diagrama JSON, PNG, informes y ZIP de código) abre el menú «Compartir» de Android. En Windows y en la web se sigue descargando.
- Para seguir en el PC se comparte el JSON (Drive, correo, Quick Share o USB) y se abre con «Importar». El camino inverso es igual.
- El formato del JSON no cambia.

### Funciones según la plataforma

- La aplicación declara qué ofrece cada anfitrión: IA y compilación/simulación. En Android no ofrece ninguna de las dos.
- La interfaz oculta lo que falta y lo explica en una nota breve.
- Los precios y la actualización del catálogo siguen disponibles si hay conexión.

### Distribución

- APK firmado, adjunto al borrador de Releases junto al ZIP de Windows.
- La clave de firma la crea y guarda el usuario. Va en los secretos de GitHub, nunca en el repositorio. Si se pierde, las instalaciones existentes no se podrán actualizar.
- La versión del APK sale de la etiqueta de Git.

## Comprobación

- Pruebas automáticas de la lógica de gestos y de las funciones por plataforma.
- Un diagrama exportado e importado de nuevo es idéntico.
- Prueba en un emulador de tablet, en horizontal y en vertical, y después en una tablet real del usuario.
- La CI compila Android en cada cambio. Las pruebas actuales de Windows y web siguen pasando.

## A criterio de quien lo construya

Nombres, reparto en archivos, duración de la pulsación larga y tamaño exacto de las zonas táctiles.
