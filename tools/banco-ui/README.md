# Banco de pruebas de la interfaz

Mide cuánto costaría hacer la ventana de Coolant en **WPF** (el diseño de `design/prototipo/`) frente a **WinForms** (lo que se usa hoy). **No toca el hardware**: no usa WMI ni nada de Acer, los datos son simulados y no necesita administrador.

```powershell
.\tools\banco-ui\medir.ps1
```

Compila en Release con ReadyToRun (igual que Coolant), abre cada versión 3 veces, alternando, y al final enseña una tabla. Cada vuelta abre la ventana, la deja 15 s con las animaciones, la cierra, espera 5 s y sale. Tarda unos 3 minutos.

Qué mide cada vuelta (se guarda en `%LOCALAPPDATA%\Coolant\banco-ui.txt`):

- **Arranque**: desde que Windows crea el proceso hasta el primer fotograma de la ventana. También desde `Main`, que es como lo mide Coolant.
- **RAM abierta**: memoria privada y working set con la ventana abierta, a los 5 y a los 15 s.
- **CPU abierta**: % de CPU del proceso entre los segundos 5 y 15 (las turbinas giran cada fotograma).
- **RAM cerrada**: memoria privada y working set 5 s después de cerrar la ventana, que es como se quedaría Coolant en la bandeja.

Modos: `winforms` (controles normales, como la ventana actual), `winforms-dibujo` (el Inicio de la maqueta en WinForms, dibujado a mano con GDI+: medidores, gota con la RAM y turbinas a 30 fps, repintando solo las zonas que se mueven), `wpf` (el mismo Inicio en WPF), y para diagnóstico `wpf-segoe`, `wpf-vacia` y `wpf-sw`. Por defecto mide `winforms`, `winforms-dibujo` y `wpf`; se eligen con `-Modos`.

Cómo leerlo: la versión WinForms se parece a la ventana actual, pero sin WMI. Lo que importa es la **diferencia** entre las dos, que se sumaría a lo que gasta Coolant hoy (13 MB privados, 1,1 s).

Para ver una sola versión a mano: `BancoUi.exe --wpf` o `BancoUi.exe --winforms` desde `%TEMP%\coolant-banco-ui`. Al final sale un resumen.

Fuentes: Unbounded y Manrope (SIL Open Font License, en `fonts/`).
