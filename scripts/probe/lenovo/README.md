# Sondeo para portátiles Lenovo (solo lectura)

Mira qué ofrece el firmware de un Lenovo gaming (Legion, LOQ, IdeaPad Gaming) para saber si Coolant puede funcionar en él. **No cambia nada**: ni modos, ni ventiladores, ni batería.

## Cómo se corre

1. Guarda `SONDEAR.cmd` y `sondeo-lenovo.ps1` en la misma carpeta. Si vienen en un .zip, **extráelo primero**.
2. Con el portátil encendido desde hace unos minutos, doble clic en `SONDEAR.cmd` y acepta el permiso de administrador. Si Windows avisa de que no conoce el archivo: *Más información → Ejecutar de todas formas*.
3. Al terminar hay un `.zip` en `Escritorio\coolant-lenovo`. Ese es el archivo que hay que mandar.

Los programas de Lenovo pueden estar abiertos: así se ve cuánta RAM usan.

## Qué guarda y qué no

- **Guarda:** modelo, versión de BIOS, CPU, GPU, versión de Windows, funciones del firmware, temperaturas, RPM, modo actual, y los programas de Lenovo y de monitorización instalados con su RAM.
- **No guarda:** nombre de usuario, nombre del equipo, número de serie ni rutas. No envía nada por internet.

El `.txt` de dentro del .zip se puede leer antes de mandarlo.

## Para quien toque el script

Solo puede llamar a los métodos de `$Permitidos`, una lista cerrada con el número de entradas de cada uno. No la sustituyas por «todo lo que empiece por `Get`». `-SoloEnumerar` no llama a ninguno. Pruebas sin hardware: `powershell -ExecutionPolicy Bypass -File tests\SondeoLenovo.Tests\pruebas.ps1`. El plan completo está en [docs/propuestas/multimarca.md](../../../docs/propuestas/multimarca.md).
