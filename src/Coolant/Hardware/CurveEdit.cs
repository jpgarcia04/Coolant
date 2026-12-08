namespace Coolant.Hardware;

/// <summary>
/// Lógica del editor de curvas arrastrable (sin interfaz, para poder probarla): mover un punto sin romper la curva.
/// </summary>
public static class CurveEdit
{
    /// <summary>Nombre de la curva que crea el editor. Al arrastrar un punto de otra curva se copia aquí.</summary>
    public const string CustomName = "Personalizada";
    /// <summary>Separación mínima entre dos puntos seguidos, en °C.</summary>
    public const int MinGap = 2;
    public const int MinTemp = 30, MaxTemp = 100; // lo que enseña la gráfica

    /// <summary>
    /// Lleva el punto <paramref name="index"/> a (temp, percent) dentro de lo permitido: entre sus vecinos de
    /// temperatura (con <see cref="MinGap"/> de margen), entre sus vecinos de velocidad (la curva nunca baja al subir
    /// la temperatura) y nunca por debajo del mínimo del firmware. Devuelve true si el punto cambió.
    /// </summary>
    public static bool MovePoint(IList<(int Temp, int Percent)> points, int index, double temp, double percent, int minPercent)
    {
        if (index < 0 || index >= points.Count) return false;
        int tLo = index > 0 ? points[index - 1].Temp + MinGap : MinTemp;
        int tHi = index < points.Count - 1 ? points[index + 1].Temp - MinGap : MaxTemp;
        int pLo = Math.Max(minPercent, index > 0 ? points[index - 1].Percent : 0);
        int pHi = index < points.Count - 1 ? points[index + 1].Percent : 100;
        tLo = Math.Max(tLo, MinTemp);
        tHi = Math.Min(tHi, MaxTemp);
        var old = points[index];
        // Si los vecinos ya no dejan hueco (curva editada a mano en curvas.json), el punto no se mueve en ese eje.
        int t = tLo <= tHi ? (int)Math.Round(Math.Clamp(temp, tLo, tHi)) : old.Temp;
        int p = pLo <= pHi ? (int)Math.Round(Math.Clamp(percent, pLo, pHi)) : old.Percent;
        if ((t, p) == old) return false;
        points[index] = (t, p);
        return true;
    }

    /// <summary>
    /// Temperatura a partir de la cual la curva ya está al 100 %, o null si no llega. Sirve para avisar de que una
    /// curva no llega al 100 % antes del límite de protección (no se impide: el límite sigue protegiendo).
    /// </summary>
    public static int? FullSpeedFrom(IReadOnlyList<(int Temp, int Percent)> points)
    {
        foreach (var (t, p) in points) if (p >= 100) return t;
        return null;
    }
}
