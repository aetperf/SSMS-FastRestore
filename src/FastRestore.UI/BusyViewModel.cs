using System;
using System.Threading;
using System.Threading.Tasks;
using FastRestore.Core.Engine;

namespace FastRestore.UI;

/// <summary>
/// A long operation of a wizard: its text at once, then, after <see cref="ProgressDelay"/>, a progress bar (the first
/// open of a backup reports how much is indexed) and a Cancel button.
/// </summary>
public sealed class BusyViewModel : ObservableObject
{
    /// <summary>How long an operation runs before its progress bar and Cancel button show (5 s; shorter in the smoke test).</summary>
    public static TimeSpan ProgressDelay { get; set; } = TimeSpan.FromSeconds(5);

    private CancellationTokenSource? _cancel;
    private DateTime _start;
    private bool _isActive;
    private string? _text;
    private bool _showProgress;
    private double? _fraction;
    private string? _detail;

    public BusyViewModel()
    {
        CancelCommand = new RelayCommand(() => _cancel?.Cancel(), () => IsActive && ShowProgress);
    }

    public RelayCommand CancelCommand { get; }

    public bool IsActive { get => _isActive; private set => Set(ref _isActive, value); }

    public string? Text { get => _text; private set => Set(ref _text, value); }

    /// <summary>True once the operation has run for <see cref="ProgressDelay"/>.</summary>
    public bool ShowProgress { get => _showProgress; private set => Set(ref _showProgress, value); }

    /// <summary>0..100 when the total is known.</summary>
    public double Percent => (_fraction ?? 0) * 100;

    public bool IsIndeterminate => _fraction is null;

    public string? Detail { get => _detail; private set => Set(ref _detail, value); }

    /// <summary>Runs <paramref name="work"/>; false when the user cancelled it. Other exceptions are the caller's.</summary>
    public async Task<bool> RunAsync(string text, Func<CancellationToken, IProgress<IndexProgress>, Task> work, CancellationToken outer)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _cancel = cancel;
        _start = DateTime.UtcNow;
        Text = text;
        Detail = null;
        SetFraction(null);
        ShowProgress = false;
        IsActive = true;
        var progress = new Progress<IndexProgress>(p =>
        {
            SetFraction(p.Fraction);
            Detail = p.Describe(DateTime.UtcNow - _start);
        });
        _ = ShowProgressLaterAsync(cancel.Token);
        try
        {
            await work(cancel.Token, progress);
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _cancel = null;
            IsActive = false;
            ShowProgress = false;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task ShowProgressLaterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(ProgressDelay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!IsActive) return;
        ShowProgress = true;
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private void SetFraction(double? fraction)
    {
        _fraction = fraction;
        Raise(nameof(Percent));
        Raise(nameof(IsIndeterminate));
    }
}
