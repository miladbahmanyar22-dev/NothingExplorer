using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NothingExplorer.ViewModels;

namespace NothingExplorer.Controls;

public partial class QuickLookOverlay : UserControl
{
    private static readonly double[] SpeedSteps = [1.0, 1.5, 2.0, 0.5];

    private readonly DispatcherTimer _mediaTimer;
    private QuickLookViewModel? _boundVm;
    private bool _isCurrentlyOpen;
    private bool _isPlaying;
    private bool _isDraggingSlider;
    private int _speedIndex;

    public QuickLookOverlay()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        _mediaTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _mediaTimer.Tick += MediaTimer_Tick;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _boundVm = e.NewValue as QuickLookViewModel;
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged += OnViewModelPropertyChanged;
            if (_boundVm.IsOpen)
            {
                PlayOpenAnimation();
            }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundVm is null) return;

        if (e.PropertyName == nameof(QuickLookViewModel.IsOpen))
        {
            if (_boundVm.IsOpen)
            {
                PlayOpenAnimation();
            }
            else
            {
                PlayCloseAnimation();
            }
        }
        else if (e.PropertyName == nameof(QuickLookViewModel.FullPath) && _isCurrentlyOpen && _boundVm.IsOpen)
        {
            ResetMediaUiState();
            PlayContentCrossFade();
        }
    }

    private void PlayOpenAnimation()
    {
        _isCurrentlyOpen = true;
        Visibility = Visibility.Visible;

        var backdropFade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        var cardFade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        var springEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.24 };
        var scaleX = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(270)) { EasingFunction = springEase };
        var scaleY = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(270)) { EasingFunction = springEase };
        var slideY = new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(250))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        BackdropGrid.BeginAnimation(OpacityProperty, backdropFade);
        ModalCard.BeginAnimation(OpacityProperty, cardFade);
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
        CardTranslate.BeginAnimation(TranslateTransform.YProperty, slideY);
    }

    private void PlayCloseAnimation()
    {
        if (!_isCurrentlyOpen && Visibility == Visibility.Collapsed)
        {
            return;
        }

        _isCurrentlyOpen = false;
        StopMediaPlayback();

        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = TimeSpan.FromMilliseconds(170);

        var backdropFade = new DoubleAnimation(BackdropGrid.Opacity, 0, duration) { EasingFunction = easeIn };
        var cardFade = new DoubleAnimation(ModalCard.Opacity, 0, duration) { EasingFunction = easeIn };
        var scaleX = new DoubleAnimation(CardScale.ScaleX, 0.90, duration) { EasingFunction = easeIn };
        var scaleY = new DoubleAnimation(CardScale.ScaleY, 0.90, duration) { EasingFunction = easeIn };
        var slideY = new DoubleAnimation(CardTranslate.Y, 12, duration) { EasingFunction = easeIn };

        backdropFade.Completed += (_, _) =>
        {
            if (!_isCurrentlyOpen)
            {
                Visibility = Visibility.Collapsed;
            }
        };

        BackdropGrid.BeginAnimation(OpacityProperty, backdropFade);
        ModalCard.BeginAnimation(OpacityProperty, cardFade);
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
        CardTranslate.BeginAnimation(TranslateTransform.YProperty, slideY);
    }

    private void PlayContentCrossFade()
    {
        var fade = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        ContentHost.BeginAnimation(OpacityProperty, fade);
    }

    // ==================== MEDIA TIMELINE & TRANSPORT CONTROLS ====================
    private void PreviewMedia_MediaOpened(object sender, RoutedEventArgs e)
    {
        _speedIndex = 0;
        SpeedButtonText.Text = "1.0×";
        PreviewMedia.SpeedRatio = 1.0;
        PreviewMedia.Volume = VolumeSlider.Value;

        if (PreviewMedia.NaturalDuration.HasTimeSpan)
        {
            var total = PreviewMedia.NaturalDuration.TimeSpan;
            SeekSlider.Maximum = Math.Max(1, total.TotalSeconds);
            TotalTimeText.Text = FormatDuration(total);
        }
        else
        {
            SeekSlider.Maximum = 100;
            TotalTimeText.Text = "--:--";
        }

        SeekSlider.Value = 0;
        ElapsedTimeText.Text = "00:00";
        PreviewMedia.Play();
        _isPlaying = true;
        PlayPauseGlyph.Text = "\uE769"; // Pause icon
        _mediaTimer.Start();
    }

    private void PreviewMedia_MediaEnded(object sender, RoutedEventArgs e)
    {
        _isPlaying = false;
        PlayPauseGlyph.Text = "\uE768"; // Play icon
        _mediaTimer.Stop();
    }

    private void MediaTimer_Tick(object? sender, EventArgs e)
    {
        if (_isDraggingSlider || !PreviewMedia.NaturalDuration.HasTimeSpan)
        {
            return;
        }

        var pos = PreviewMedia.Position;
        SeekSlider.Value = pos.TotalSeconds;
        ElapsedTimeText.Text = FormatDuration(pos);
    }

    private void SeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSlider = true;
    }

    private void SeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSlider = false;
        PreviewMedia.Position = TimeSpan.FromSeconds(SeekSlider.Value);
        ElapsedTimeText.Text = FormatDuration(PreviewMedia.Position);
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingSlider)
        {
            ElapsedTimeText.Text = FormatDuration(TimeSpan.FromSeconds(e.NewValue));
        }
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlayPause();
    private void MediaSurface_Click(object sender, MouseButtonEventArgs e) => TogglePlayPause();

    private void TogglePlayPause()
    {
        if (_isPlaying)
        {
            PreviewMedia.Pause();
            _isPlaying = false;
            PlayPauseGlyph.Text = "\uE768";
            _mediaTimer.Stop();
        }
        else
        {
            PreviewMedia.Play();
            _isPlaying = true;
            PlayPauseGlyph.Text = "\uE769";
            _mediaTimer.Start();
        }
    }

    private void SeekBackward_Click(object sender, RoutedEventArgs e)
    {
        var target = PreviewMedia.Position - TimeSpan.FromSeconds(10);
        PreviewMedia.Position = target < TimeSpan.Zero ? TimeSpan.Zero : target;
        ElapsedTimeText.Text = FormatDuration(PreviewMedia.Position);
        SeekSlider.Value = PreviewMedia.Position.TotalSeconds;
    }

    private void SeekForward_Click(object sender, RoutedEventArgs e)
    {
        var target = PreviewMedia.Position + TimeSpan.FromSeconds(10);
        if (PreviewMedia.NaturalDuration.HasTimeSpan && target > PreviewMedia.NaturalDuration.TimeSpan)
        {
            target = PreviewMedia.NaturalDuration.TimeSpan;
        }

        PreviewMedia.Position = target;
        ElapsedTimeText.Text = FormatDuration(PreviewMedia.Position);
        SeekSlider.Value = PreviewMedia.Position.TotalSeconds;
    }

    private void SpeedButton_Click(object sender, RoutedEventArgs e)
    {
        _speedIndex = (_speedIndex + 1) % SpeedSteps.Length;
        var speed = SpeedSteps[_speedIndex];
        PreviewMedia.SpeedRatio = speed;
        SpeedButtonText.Text = $"{speed:0.0}×";
    }

    private void MuteMedia_Click(object sender, RoutedEventArgs e)
    {
        PreviewMedia.IsMuted = !PreviewMedia.IsMuted;
        MuteGlyph.Text = PreviewMedia.IsMuted ? "\uE74F" : "\uE767";
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PreviewMedia is null) return;
        PreviewMedia.Volume = e.NewValue;
        if (e.NewValue > 0 && PreviewMedia.IsMuted)
        {
            PreviewMedia.IsMuted = false;
            MuteGlyph.Text = "\uE767";
        }
    }

    private void ImageSurface_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && _boundVm is not null)
        {
            if (e.Delta > 0) _boundVm.ZoomInCommand.Execute(null);
            else _boundVm.ZoomOutCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void StopMediaPlayback()
    {
        _mediaTimer.Stop();
        _isPlaying = false;
        PreviewMedia.Stop();
    }

    private void ResetMediaUiState()
    {
        _mediaTimer.Stop();
        _isPlaying = false;
        SeekSlider.Value = 0;
        ElapsedTimeText.Text = "00:00";
        TotalTimeText.Text = "00:00";
    }

    private static string FormatDuration(TimeSpan ts)
    {
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private void Backdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is QuickLookViewModel vm)
        {
            vm.Close();
        }
    }

    private void ModalCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }
}
