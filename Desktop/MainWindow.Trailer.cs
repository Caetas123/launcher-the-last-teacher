using System.IO;
using System.Windows;
using System.Windows.Media;

namespace LastTeacher.Desktop;

public partial class MainWindow
{
    private static readonly Geometry PauseIcon = Geometry.Parse("M0,0 H4 V12 H0 Z M8,0 H12 V12 H8 Z");
    private static readonly Geometry PlayIcon = Geometry.Parse("M0,0 H4 V2 H8 V4 H12 V8 H8 V10 H4 V12 H0 Z");
    private const string Speaker = "M0,4 H4 V2 H6 V0 H8 V14 H6 V12 H4 V10 H0 Z ";
    private static readonly Geometry VolumeIcon = Geometry.Parse(Speaker +
        "M10,4 H12 V10 H10 Z M14,1 H16 V3 H18 V11 H16 V13 H14 V11 H16 V3 H14 Z");
    private static readonly Geometry MutedIcon = Geometry.Parse(Speaker +
        "M10,3 H12 V5 H16 V3 H18 V5 H16 V9 H18 V11 H16 V9 H12 V11 H10 V9 H12 V5 H10 Z");

    private bool trailerPlaying;
    private bool trailerUnavailable;

    private void InitializeTrailer()
    {
        Loaded += (_, _) => UpdatePlayback();
        IsVisibleChanged += (_, _) => UpdatePlayback();
        StateChanged += (_, _) => UpdatePlayback();
        Activated += (_, _) => UpdatePlayback();
        Deactivated += (_, _) => UpdatePlayback();
        Closed += (_, _) => Trailer.Close();
    }

    private void RefreshTrailerControls()
    {
        bool enabled = profile.Settings.Motion;
        MotionLabel.Text = enabled ? T("Pausar", "Pause") : T("Reproduzir", "Play");
        MotionIcon.Data = enabled ? PauseIcon : PlayIcon;
        Trailer.IsMuted = profile.Settings.TrailerMuted;
        SoundIcon.Data = Trailer.IsMuted ? MutedIcon : VolumeIcon;
        SoundButton.ToolTip = Trailer.IsMuted ? T("Ativar som", "Unmute") : T("Silenciar", "Mute");
    }

    private void UpdatePlayback()
    {
        // The hidden direct-play window must never open a decoder or play audio.
        bool play = !trailerUnavailable && !closing && profile.Settings.Motion &&
            IsLoaded && IsVisible && IsActive && WindowState != WindowState.Minimized;
        if (play == trailerPlaying)
            return;
        trailerPlaying = play;
        if (play)
        {
            Trailer.Source ??= new Uri(Path.Combine(AppContext.BaseDirectory, "Media", "trailer.mp4"));
            Trailer.Play();
        }
        else
        {
            Trailer.Pause();
        }
    }

    private void TrailerOpened(object sender, RoutedEventArgs e) => TrailerPoster.Visibility = Visibility.Collapsed;

    private void TrailerEnded(object sender, RoutedEventArgs e)
    {
        Trailer.Position = TimeSpan.Zero;
        if (trailerPlaying)
            Trailer.Play();
    }

    private void TrailerFailed(object sender, ExceptionRoutedEventArgs e)
    {
        // A missing file or Windows media component must not prevent access to the game.
        trailerUnavailable = true;
        trailerPlaying = false;
        Trailer.Close();
        TrailerPoster.Visibility = Visibility.Visible;
        TrailerControls.Visibility = Visibility.Collapsed;
        profile.Log(e.ErrorException);
    }

    private void MotionClicked(object sender, RoutedEventArgs e) =>
        SaveTrailerSettings(profile.Settings with { Motion = !profile.Settings.Motion });

    private void SoundClicked(object sender, RoutedEventArgs e) =>
        SaveTrailerSettings(profile.Settings with { TrailerMuted = !profile.Settings.TrailerMuted });

    private void SaveTrailerSettings(Preferences settings)
    {
        try
        {
            profile.Save(settings);
            RefreshTrailerControls();
            UpdatePlayback();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DisplayError(error);
        }
    }
}
