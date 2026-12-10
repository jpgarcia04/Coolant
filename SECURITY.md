# Seguridad

<p><b>Español</b> · <a href="#english">English</a></p>

## Cómo avisar de un fallo

**No abras un issue público.** Usa el aviso privado de GitHub: pestaña **Security** del repo → **Report a vulnerability** ([enlace directo](https://github.com/jpgarcia04/coolant/security/advisories/new)). Solo lo ve el mantenedor.

Incluye la versión de Coolant, los pasos para reproducirlo y qué consigue un atacante. Es un proyecto personal: la respuesta es lo antes posible, sin plazo garantizado. Cuando haya arreglo, se publica una versión nueva y se cuenta en el [CHANGELOG](CHANGELOG.md).

## Versiones con soporte

Solo la última versión publicada en [Releases](https://github.com/jpgarcia04/coolant/releases/latest).

## Qué interesa especialmente

Coolant corre **como administrador** y se instala en `C:\Program Files\Coolant`. Interesa sobre todo:

- Cualquier forma de que un programa **sin** permisos de administrador consiga que Coolant ejecute algo suyo con permisos de administrador: la tarea programada de *Iniciar con Windows*, los archivos de `%LOCALAPPDATA%\Coolant` (ajustes, curvas, reglas, historial), DLL o ejecutables que Coolant cargue o lance, el instalador.
- Cualquier forma de que Coolant escriba en el firmware algo que no esté en su lista blanca (`AcerWmi.Set`), o de dejar los ventiladores en manual sin que actúen sus protecciones.

Queda fuera lo que exige ya ser administrador en el equipo o tener acceso físico a él.

## Cómo comprobar el instalador

El instalador todavía **no está firmado**, así que Windows SmartScreen puede avisar de "editor desconocido". Cada Release publica el SHA-256 de `Coolant-Setup.exe` (en las notas y en `SHA256SUMS.txt`). Para comprobarlo:

```powershell
Get-FileHash .\Coolant-Setup.exe -Algorithm SHA256
```

---

<a id="english"></a>

## English

**Do not open a public issue.** Use GitHub's private reporting: the repo's **Security** tab → **Report a vulnerability** ([direct link](https://github.com/jpgarcia04/coolant/security/advisories/new)). Include the Coolant version, steps to reproduce and what an attacker gains. This is a personal project: answers come as soon as possible, with no guaranteed timeline. Only the latest release is supported.

Coolant runs **as administrator**. Of most interest: any way for a non-admin program to get Coolant to run its code elevated (the *Start with Windows* scheduled task, files in `%LOCALAPPDATA%\Coolant`, DLLs or executables Coolant loads or starts, the installer), and any way to make Coolant write to the firmware outside its whitelist (`AcerWmi.Set`) or leave the fans in manual without its protections. Out of scope: anything that already requires admin rights or physical access.

The installer is **not signed yet**. Each release lists the SHA-256 of `Coolant-Setup.exe`; check it with `Get-FileHash .\Coolant-Setup.exe -Algorithm SHA256`.
