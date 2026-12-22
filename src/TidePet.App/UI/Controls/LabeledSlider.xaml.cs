using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TidePet.UI.Controls;

/// <summary>滑条 + 步进 / 手输输入框（方案 §F1「滑条 + 步进/手输输入框」）。</summary>
public partial class LabeledSlider : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(LabeledSlider),
        new PropertyMetadata(string.Empty, OnTitleChanged));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value),
        typeof(double),
        typeof(LabeledSlider),
        new FrameworkPropertyMetadata(
            0d,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnValuePropertyChanged));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum),
        typeof(double),
        typeof(LabeledSlider),
        new PropertyMetadata(0d, OnLayoutPropertyChanged));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum),
        typeof(double),
        typeof(LabeledSlider),
        new PropertyMetadata(100d, OnLayoutPropertyChanged));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step),
        typeof(double),
        typeof(LabeledSlider),
        new PropertyMetadata(1d));

    public static readonly DependencyProperty IsIntegerProperty = DependencyProperty.Register(
        nameof(IsInteger),
        typeof(bool),
        typeof(LabeledSlider),
        new PropertyMetadata(false, OnLayoutPropertyChanged));

    public static readonly DependencyProperty UnitSuffixProperty = DependencyProperty.Register(
        nameof(UnitSuffix),
        typeof(string),
        typeof(LabeledSlider),
        new PropertyMetadata(string.Empty, OnLayoutPropertyChanged));

    private bool _syncing;

    public LabeledSlider()
    {
        InitializeComponent();

        ValueSlider.ValueChanged += OnSliderValueChanged;
        ValueBox.LostFocus += OnValueBoxLostFocus;
        ValueBox.KeyDown += OnValueBoxKeyDown;
        DecreaseButton.Click += (_, _) => Nudge(-1d);
        IncreaseButton.Click += (_, _) => Nudge(1d);

        SyncAll();
    }

    /// <summary>值变化（用户操作触发，回填时会抑制）。</summary>
    public event EventHandler<double>? ValueChanged;

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double Step
    {
        get => (double)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    public bool IsInteger
    {
        get => (bool)GetValue(IsIntegerProperty);
        set => SetValue(IsIntegerProperty, value);
    }

    public string UnitSuffix
    {
        get => (string)GetValue(UnitSuffixProperty);
        set => SetValue(UnitSuffixProperty, value);
    }

    private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LabeledSlider slider)
        {
            slider.TitleText.Text = (string)e.NewValue;
        }
    }

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LabeledSlider slider)
        {
            slider.SyncAll();
        }
    }

    private static void OnValuePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LabeledSlider slider)
        {
            slider.SyncAll();
            slider.ValueChanged?.Invoke(slider, slider.Value);
        }
    }

    private void OnSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
        {
            return;
        }

        SetCurrentValue(ValueProperty, Clamp(e.NewValue));
    }

    private void OnValueBoxLostFocus(object sender, RoutedEventArgs e) => CommitText();

    private void OnValueBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitText();
            e.Handled = true;
        }
    }

    private void Nudge(double direction)
    {
        double delta = Math.Abs(Step) < double.Epsilon ? 1d : Step;
        SetCurrentValue(ValueProperty, Clamp(Value + (direction * delta)));
    }

    private void CommitText()
    {
        if (_syncing)
        {
            return;
        }

        string digits = ExtractNumber(ValueBox.Text);
        if (double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            SetCurrentValue(ValueProperty, Clamp(parsed));
        }

        SyncAll();
    }

    private double Clamp(double value)
    {
        if (value < Minimum)
        {
            value = Minimum;
        }
        else if (value > Maximum)
        {
            value = Maximum;
        }

        return IsInteger ? Math.Round(value) : value;
    }

    private void SyncAll()
    {
        _syncing = true;
        try
        {
            if (Math.Abs(ValueSlider.Minimum - Minimum) > double.Epsilon)
            {
                ValueSlider.Minimum = Minimum;
            }

            if (Math.Abs(ValueSlider.Maximum - Maximum) > double.Epsilon)
            {
                ValueSlider.Maximum = Maximum;
            }

            double clamped = Clamp(Value);
            if (Math.Abs(ValueSlider.Value - clamped) > 1e-9)
            {
                ValueSlider.Value = clamped;
            }

            string text = FormatValue(clamped);
            if (ValueBox.Text != text)
            {
                ValueBox.Text = text;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private string FormatValue(double value)
    {
        string number = IsInteger
            ? ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture)
            : value.ToString("F2", CultureInfo.InvariantCulture);

        return UnitSuffix.Length == 0 ? number : number + UnitSuffix;
    }

    private static string ExtractNumber(string text)
    {
        StringBuilder builder = new();
        bool started = false;
        foreach (char c in text)
        {
            if (char.IsDigit(c) || (c == '.' && started && !builder.ToString().Contains('.'))
                || ((c == '-' || c == '+') && !started))
            {
                if (c != '+')
                {
                    builder.Append(c);
                }

                started = true;
            }
            else if (started)
            {
                break;
            }
        }

        return builder.ToString();
    }
}
