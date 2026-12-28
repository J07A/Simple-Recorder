# Grabadora sencilla para Windows

Portación independiente para Windows 10/11 de 64 bits. Se publica como una aplicación autónoma para que no haya que instalar .NET en el equipo de destino.

## Build automático

Cada cambio en `windows/` inicia el workflow `Windows build` en GitHub Actions. Al terminar, abre la ejecución y descarga el artefacto `GrabadoraSencilla-Windows-x64`.

## Características incluidas

- Entrada de audio mono o estéreo, medidores L/R y grabación WAV, MP3 o M4A.
- Grabación de video MP4 con cámara y micrófono seleccionables.
- Procesamiento de audio con filtro pasaaltos, EQ de cinco bandas y compresor.
- Perfiles, reproducción de grabaciones recientes y selección de carpeta.

La app usa NAudio para entrada/salida y codificación de audio mediante Media Foundation de Windows. La grabación de video usa Windows MediaCapture.

Para permitir cámara y micrófono, habilita el acceso de aplicaciones de escritorio en Configuración de Windows → Privacidad y seguridad → Cámara y Micrófono.
