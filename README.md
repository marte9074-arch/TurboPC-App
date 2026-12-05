# TurboPC

Panel de optimización y monitoreo para **Windows**, con app Android complementaria (**Turbo Android**).

- **PC:** app WPF (.NET 8, `net8.0-windows`), versión `1.2.0`, nombre de producto `TurboPC`. Requiere **administrador** (`requireAdministrator`) para sensores, disco, Windows Update, registro y servicios. Soporta Windows 10/11.
- **Android:** app `com.turbopc.mobile`, `net8.0-android`, versión `1.0`, minSdk 21, `arm64`/`arm`. Lee sensores del propio teléfono y se conecta al PC por **WiFi** o **USB** para ver sus datos y reflejar su pantalla. Funciona con o sin **root** (con root lee más sensores/frecuencias/particiones).

Descarga los ejecutables en la sección **[Releases](https://github.com/marte9074-arch/TurboPC-App/releases)**:
- Windows: `TurboPC-Setup-1.2.0.exe` (instalador) o `TurboPC-App.exe` (portable).
- Android: `TurboPC-Mobile-release.apk`.

---

## Requisitos

**PC**
- Windows 10/11 x64
- .NET 8 (incluido en el ejecutable autocontenido)
- Administrador
- (Opcional) **PawnIO** para temperaturas reales; también **ADB** para conexión USB con el móvil; **Inno Setup 6** para compilar el instalador

**Android**
- Android 5.0+ (API 21), `arm64`/`arm`
- Para PC por WiFi: misma red; por USB: Depuración USB
- (Opcional) root/Magisk para sensores restringidos

---

## PC (TurboPC) — funciones

### Monitoreo en tiempo real
- **Información del sistema en vivo** desde Windows: procesador (modelo, núcleos, hilos, reloj), uso real de CPU (como el Administrador de tareas, vía `GetSystemTimes`), memoria RAM (total/usada/libre/%), almacenamiento (todas las unidades, espacio libre/usado, formato, tipo), tarjetas gráficas y red (nombre, IP, MAC).
- **Tarjetas gráficas:** nombre, procesador, driver, VRAM, uso, temperatura, reloj (**LibreHardwareMonitor**, incl. NVIDIA/AMD/Intel).
- **Temperatura CPU:** sensor real con **LibreHardwareMonitor** (CPU Package / núcleos / cualquier sensor); respaldo **ACPI/WMI** marcado como *aproximado*; `null`/no disponible si no hay sensor. Botón **Instalar sensor real** que descarga e instala **PawnIO** oficial verificando **SHA-256** (`PawnIO_setup.exe`, `-install -silent`, acepta código 3010).
- **Sistema y placa:** versión de Windows, uptime, placa base, BIOS, frecuencia de refresco.
- **Rendimiento en tiempo real:** historial de los **últimos 60 s** de CPU, RAM y GPU (uso, temp, reloj núcleo, VRAM, promedio, resumen del periodo); **pausar**; **exportar CSV**.
- **Salud de tu PC:** puntuación, diagnóstico rápido, recomendaciones automáticas, uptime, avisos; **Optimización rápida**.
- **Procesos con más consumo de RAM** (top 5) y **apps con más CPU** (top 5).
- **Analizar mi PC** (datos reales del sistema) y **Limpiar %TEMP%**.
- **Exportar informe** (`.txt`: `TurboPC-informe-…`, procesador, núcleos, RAM, etc.).
- **Reiniciar como administrador** si no tienes privilegios.

### Optimización y limpieza (OptimizationService)
Acciones reales con confirmación donde aplica; muchas requieren administrador. Crea/usa puntos de restauración en las marcadas.

**Básicas**
- Optimizar RAM (`FreeRamAsync`)
- Limpiar temporales (`%TEMP%`, Windows Temp)
- Vaciar papelera de reciclaje
- Vaciar caché DNS (`ipconfig /flushdns`)
- Activar alto rendimiento (plan de energía **High Performance**)
- Optimizar disco (`defrag`/optimizar la unidad elegida)
- Limpiar Windows Update (`SoftwareDistribution`, `Catroot2`, etc.)
- **Modo gaming** (alto rendimiento + RAM + DNS + Modo juego de Windows)

**Limpieza profunda**
- Reportes de errores (Windows Error Reporting, minivolcados, `.dmp`)
- Cola de impresión (spooler)
- Caché de miniaturas e iconos del Explorador
- Caché de Microsoft Store
- Delivery Optimization
- Cachés de apps (Chrome, Edge, Firefox, Discord, Teams, Spotify; no borra sesiones ni contraseñas)
- Registros de eventos (Aplicación/Sistema)
- Limpiar **Prefetch**
- Vaciar registros

**Red**
- **DNS Cloudflare** `1.1.1.1 / 1.0.0.1`
- **DNS Google** `8.8.8.8 / 8.8.4.4`
- **Renovar IP y ARP** (`arp -d`, `ipconfig /renew`)
- **Restablecer pila de red** (Winsock + TCP/IP; requiere reinicio)
- **Desactivar IPv6** / **Reactivar IPv6**
- (Avanzado) Desactivar **Nagle** (baja latencia en juegos; requiere reinicio)

**Rendimiento y energía**
- **Rendimiento máximo** (`Ultimate Performance`)
- **Efectos visuales rápidos** (menos animaciones/transparencias)
- **Desactivar telemetría** (DiagTrack/servicios de seguimiento)
- (Avanzado) Desactivar **SysMain**, **Windows Search**, **Game DVR**, **Power Throttling**, **compresión de memoria**, **hibernación** (libera `hiberfil.sys`; pierdes hibernación/arranque rápido), ocultar **Cortana/Widgets/Copilot/búsqueda**, tareas de telemetría, servicios extra

**Perfiles de energía**
- **Perfil gaming:** alto rendimiento + RAM + DNS + Modo juego
- **Perfil trabajo:** plan equilibrado + DNS limpia
- **Perfil batería:** ahorro de energía + RAM
- **Equilibrado** (`Balanced`) / **Ahorro de energía** (`Power Saver`)
- **Restaurar valores recomendados** (revierte los ajustes de las acciones "no seguras")

**Mantenimiento**
- **Reiniciar Explorador** (`explorer.exe`)
- **Reparar sistema (SFC + DISM)** (puede tardar 10-30 min)
- **Limpieza semanal** (tarea programada cada domingo 3:00 que limpia temporales)
- **Cerrar apps con más CPU** (top 5; pierdes trabajo no guardado)
- **Punto de restauración** del sistema
- **Desactivar servicios** (DiagTrack, MapsBroker, Fax, etc.; más: RemoteRegistry, WerSvc, PcaSvc, WMPNetworkSvc…)
- Crear punto de restauración antes de cambios importantes

**Sección "No seguras — solo para expertos"** con disclaimer y opción **Restaurar valores recomendados**.

### Programas de inicio (StartupManager)
- Lista apps de inicio de **registro** (HKCU/HKLM Run, 32-bit) y **carpetas** de inicio (usuario/todos).
- Ver comando, origen, estado, impacto; **abrir ubicación**; **actualizar**.
- **Activar/desactivar** (registro → guarda en `Software\TurboPC\DisabledStartup`; carpeta → renombra `.disabled`).
- **Añadir programa** al inicio del usuario.

### Conexión con el móvil (sección "Móvil")
- Servidor local **puerto 8138**.
- **WiFi** (misma red; muestra IPs; copiar datos) o **USB** (túnel automático con **ADB** `adb reverse tcp:8138 tcp:8138`; busca `adb.exe`, Android SDK, etc.; re-aplica cada 8 s).
- **Ver cómo conectar**, **desconectar celular**, **activar/desactivar conexión móvil** (apaga servidor 8138 + túnel USB).
- Estado (conectado/fase, última conexión, dispositivos USB).
- **Segunda pantalla / espejo:** captura JPEG de pantalla (`/frame`), app Android `MirrorActivity`.

### API local del monitor (MonitorServer, `0.0.0.0:8138`)
- `GET /` / `/index.html` — página web embebida (CPU/GPU en vivo + captura + JSON).
- `GET /ping` — `{ turbo, name: "TurboPC", port: 8138 }`
- `GET /stats` — snapshot JSON (camelCase): `time`, `host`, `cpu` (name/cores/threads/usage), `gpu`, `gpus[]`, `ram`, `temp`, `disks[]`, `processes[]`, `sys`, `network[]`.
- `GET /frame`, `/frame.jpg`, `/mirror` — JPEG de pantalla (cache ~120 ms, calidad 60).
- CORS `*`, `no-store`, `Connection: close`. **Sin autenticación.**

---

## Android (Turbo Android) — funciones

Nombre `Turbo Android 1.0`. Tabs: **Inicio, CPU, Sensores, Batería, Almacenamiento, Sistema, PC**. Actualiza cada ~5 s (PC cada 1,5 s).

### Teléfono propio
- **Inicio:** salud del teléfono (puntuación 0-100 + estado + resumen + avisos), batería, RAM, almacenamiento, CPU, temperaturas, root.
- **CPU:** modelo, SoC, hardware, arquitectura, núcleos, ABIs; carga media; **núcleos y frecuencias** (cpufreq min/max/governor/current; uso por núcleo si hay root); **GPU** (modelo, freq, rango, gobernador, carga, temp); **frecuencias del sistema** (devfreq).
- **Sensores:** todas las **zonas térmicas** (`/sys/class/thermal`, lectura cruda, agrupación, máximo; normalización milicelsius/décimas); temperatura de batería; sin sensores avisa; con root más sensores.
- **Batería:** %, estado, carga, temperatura, voltaje (mV), corriente (mA), potencia (W), salud, tecnología, ciclos, carga actual/máxima (mAh); atajo **Ahorro de batería**.
- **Almacenamiento:** interno usado/libre/%, **particiones** (`/data`, `/system`, etc., tamaño, FS); **limpiar caché de Turbo Android**; ajustes de almacenamiento; (sin root no se borra caché de otras apps).
- **Sistema:** dispositivo (fabricante, marca, modelo, placa, hardware, SoC, ABIs), Android versión/API, kernel, build, parche de seguridad, **SELinux**, uptime, red/IP, **root** (`su`, Magisk; solicitar root); no modifica frecuencias/voltajes.
- **Monitor en segundo plano** (`TempMonitorService`, foreground): notificación persistente **CPU °C · GPU °C · Batería °C** cada 5 s; botón **Detener**; pide permiso de notificaciones. Funciona sin root (lee sysfs; fallback battery manager; con root usa `su`).

### PC (pestaña "PC")
- Conectar por **WiFi** (IP:8138, recordada) o **USB** (`127.0.0.1:8138`); cambiar IP; estado.
- CPU PC, GPU PC, temp CPU, RAM PC, procesador, gráfica, discos (4), procesos con más RAM (6), sistema PC, **red PC**.
- **Segunda pantalla:** `MirrorActivity`, fetch JPEG `/frame` cada 350 ms, pantalla del PC.
- PC requiere **TurboPC abierto** y conexión móvil activada; USB requiere **Depuración USB**.

---

## Conexión PC ↔ Android

1. Abre **TurboPC** en Windows (admin) y activa **conexión móvil** (servidor `8138`).
2. En Android, pestaña **PC**:
   - **WiFi:** misma red; escribe `http://IP-DEL-PC:8138`.
   - **USB:** cable + Depuración USB; TurboPC crea `adb reverse tcp:8138 tcp:8138`; app usa `http://127.0.0.1:8138`.
3. **Conectar** y/o **Abrir pantalla del PC** (segunda pantalla).

---

## Compilar

**PC (Windows)**
```powershell
# Requiere .NET 8 SDK
dotnet build -c Release
# Autocontenido + instalador (Inno Setup 6; winget install JRSoftware.InnoSetup)
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
# -> publish\TurboPC-App.exe ; installer\TurboPC-Setup-X.Y.Z.exe
```

**Sensor PawnIO**
```powershell
powershell -ExecutionPolicy Bypass -File .\install-pawnio.ps1
```
(o botón **Instalar sensor real** en la app; descarga `PawnIO_setup.exe` oficial y verifica **SHA-256**).

**Inicio con Windows**
```powershell
powershell -ExecutionPolicy Bypass -File .\install-startup.ps1 -Exe "C:\ruta\TurboPC-App.exe"
```
(crea tarea programada al iniciar sesión, `RunLevel Highest`, retardo 15 s).

**Android**
```powershell
dotnet workload install android
dotnet build mobile\TurboPCMobile -c Release
# APK con scripts (release firmado usa mobile\keys\, no incluido en el repo)
powershell -ExecutionPolicy Bypass -File mobile\build-apk.ps1
powershell -ExecutionPolicy Bypass -File mobile\build-release-apk.ps1
```

---

## Seguridad / notas

- **No se sube** ninguna clave ni contraseña: `mobile\keys\` (keystore + `password.txt`), `*.keystore`, `*.jks`, `*.apk`, artefactos de compilación (`bin`, `obj`, `publish`, `installer`, `$out`) están en `.gitignore`.
- El driver **PawnIO** se descarga del repositorio oficial y se verifica **SHA-256**.
- El servidor móvil **no tiene autenticación** y usa **HTTP sin cifrar**; úsalo solo en redes de confianza o por USB. Puedes **desactivar la conexión móvil** en cualquier momento.
- Requiere **administrador**; muchas acciones modifican registro, servicios, energía y red; revisa disclaimers, crea **puntos de restauración** y usa **Restaurar valores recomendados**.
- Android: `usesCleartextTraffic`; funciona sin root pero con root lee más; no modifica parámetros del sistema.

## Estructura

- `MainWindow.xaml(.cs)`, `App.xaml` — UI WPF, secciones, tarjetas de optimización
- `OptimizationService.cs` — acciones de limpieza/optimización
- `MonitorServer.cs`, `ScreenCapture.cs`, `PcSnapshot.cs` — servidor `:8138`, captura JPEG, modelo
- `UsbBridge.cs` — túnel ADB USB
- `TemperatureReader.cs`, `SystemInfoProvider.cs`, `CpuUsageReader.cs`, `NativeMethods.cs` — sensores/hardware
- `StartupManager.cs` — programas de inicio
- `SensorDriverInstaller.cs`, `install-pawnio.ps1` — PawnIO
- `build-installer.ps1`, `TurboPC.iss`, `install-startup.ps1`, `app.manifest` — empaquetado/inicio
- `mobile/TurboPCMobile/` — app Android (`MainActivity`, `MirrorActivity`, `TempMonitorService`, `PcClient`, `DeviceProbe`, `RootShell`, `MobileModels`, `build-apk.ps1`, `build-release-apk.ps1`)
