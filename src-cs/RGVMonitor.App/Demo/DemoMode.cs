namespace RGVMonitor.App.Demo;

/// Modo demo: la interfaz se rellena con una partida inventada (con imágenes reales de
/// valorant-api.com) para revisarla sin VALORANT abierto. Se activa arrancando con
/// `--demo` o con la variable de entorno `RGV_DEMO=1`. En demo no se conecta con el
/// juego ni se escribe nada en %APPDATA%\RGVMonitor (las notas viven solo en memoria).
public static class DemoMode
{
    /// Se calcula una sola vez, al arrancar: ni los argumentos ni el entorno cambian.
    public static bool IsEnabled { get; } = Detect();

    private static bool Detect()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Skip(1).Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase)))
            return true;
        return Environment.GetEnvironmentVariable("RGV_DEMO") == "1";
    }
}

/// Estados de la pestaña Partida que se recorren con Ctrl+Shift+D (en este orden).
public enum DemoState
{
    Idle,
    Queue,
    Pregame,
    Ingame,
}
