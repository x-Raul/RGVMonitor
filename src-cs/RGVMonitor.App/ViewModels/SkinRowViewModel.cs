using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RGVMonitor.Core.Models;
using Windows.UI;

namespace RGVMonitor.App.ViewModels;

/// Fila de la tabla de skins, con color de equipo, agente e imágenes de skin.
public class SkinRowViewModel
{
    public SkinRowViewModel(PlayerSkins s)
    {
        Puuid = s.Puuid;
        Name = s.Name;
        IsAlly = s.IsAlly;
        VandalName = s.Vandal.Name;
        PhantomName = s.Phantom.Name;
        SheriffName = s.Sheriff.Name;
        VandalIcon = ToImage(s.Vandal.Icon);
        PhantomIcon = ToImage(s.Phantom.Icon);
        SheriffIcon = ToImage(s.Sheriff.Icon);
        AgentName = s.AgentName;
        AgentIcon = ToImage(s.AgentIcon);
        // Aviso si lleva la Vandal o la Phantom por defecto (sin skin).
        NoSkinWarning = (s.Vandal.IsStandard, s.Phantom.IsStandard) switch
        {
            (true, true) => "Sin skin de Vandal ni de Phantom",
            (true, false) => "Sin skin de Vandal",
            (false, true) => "Sin skin de Phantom",
            _ => ""
        };
        NoSkinVisibility = NoSkinWarning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        VandalOpacity = s.Vandal.IsStandard ? 0.45 : 1;
        PhantomOpacity = s.Phantom.IsStandard ? 0.45 : 1;
        TeamBrush = new SolidColorBrush(
            s.IsAlly ? Color.FromArgb(255, 76, 151, 237) : Color.FromArgb(255, 238, 77, 77));

        // Presentación del tablero de skins (rediseño 2.0).
        SheriffOpacity = s.Sheriff.IsStandard ? 0.45 : 1;
        VandalLabel = ShortName(s.Vandal.Name, "Vandal");
        PhantomLabel = ShortName(s.Phantom.Name, "Phantom");
        SheriffLabel = ShortName(s.Sheriff.Name, "Sheriff");
        VandalTagVisibility = s.Vandal.IsStandard ? Visibility.Visible : Visibility.Collapsed;
        PhantomTagVisibility = s.Phantom.IsStandard ? Visibility.Visible : Visibility.Collapsed;
        SheriffTagVisibility = s.Sheriff.IsStandard ? Visibility.Visible : Visibility.Collapsed;
        TeamTintBrush = (Brush)Application.Current.Resources[s.IsAlly ? "AllyTintBrush" : "EnemyTintBrush"];
    }

    private static ImageSource? ToImage(string url)
        => string.IsNullOrEmpty(url) ? null : new BitmapImage(new System.Uri(url));

    // "Reaver Vandal" → "Reaver": la casilla ya dice de qué arma es. Si el nombre no
    // termina en el arma (o solo es el arma) se deja entero.
    private static string ShortName(string name, string weapon)
    {
        var value = (name ?? "").Trim();
        if (value.Length > weapon.Length + 1
            && value.EndsWith(" " + weapon, System.StringComparison.OrdinalIgnoreCase))
            return value[..^(weapon.Length + 1)].TrimEnd();
        return value.Length > 0 ? value : "—";
    }

    public string Puuid { get; }
    public string Name { get; }
    public bool IsAlly { get; }
    public string VandalName { get; }
    public string PhantomName { get; }
    public string SheriffName { get; }
    public ImageSource? VandalIcon { get; }
    public ImageSource? PhantomIcon { get; }
    public ImageSource? SheriffIcon { get; }
    public string AgentName { get; }
    public ImageSource? AgentIcon { get; }
    public Brush TeamBrush { get; }
    public string NoSkinWarning { get; }
    public Visibility NoSkinVisibility { get; }
    public double VandalOpacity { get; }
    public double PhantomOpacity { get; }

    /// Nombre de la skin sin el arma ("Reaver"), para el pie de cada casilla.
    public string VandalLabel { get; }
    public string PhantomLabel { get; }
    public string SheriffLabel { get; }
    /// Etiqueta "Sin skin" de cada casilla (arma por defecto).
    public Visibility VandalTagVisibility { get; }
    public Visibility PhantomTagVisibility { get; }
    public Visibility SheriffTagVisibility { get; }
    /// La Sheriff por defecto también se atenúa en el tablero (no cuenta para el aviso).
    public double SheriffOpacity { get; }
    /// Tinte suave del equipo (fondo del avatar).
    public Brush TeamTintBrush { get; }
}
