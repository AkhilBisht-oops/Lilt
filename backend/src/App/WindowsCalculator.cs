using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace Voice.App;

public interface ICalculator
{
    Task ShowAsync(Calculation calculation, CancellationToken token);
}

internal sealed class CalculatorFailure(string message) : Exception(message);

// Only button invocations in a fresh Windows Calculator. No global keystrokes,
// no clipboard access, no script interpreter and no clearing an existing calculation.
internal sealed class WindowsCalculator(IWindowControl windows) : ICalculator
{
    static string Button(char key) => key switch
    {
        >= '0' and <= '9' => "num" + key + "Button",
        '+' => "plusButton", '-' => "minusButton", '*' => "multiplyButton", '/' => "divideButton",
        '.' => "decimalSeparatorButton", '=' => "equalButton",
        _ => throw new InvalidDataException("Invalid calculator key.")
    };

    static AutomationElement? Find(AutomationElement root, string id) => root.FindFirst(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    static bool Matches(AutomationElement display, decimal value)
    {
        string text = Regex.Replace(display.Current.Name.Replace('−', '-'), @"[^\p{Nd},.\-]", "");
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var shown)) return false;
        return shown == value || (shown != 0 && value != 0 &&
            Math.Abs(shown - value) <= Math.Abs(value) * 0.000000000000001m);
    }

    public async Task ShowAsync(Calculation calculation, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            await Task.Run(() => EnterAsync(calculation, timeout.Token), timeout.Token).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (CalculatorFailure) { throw; }
        catch { throw new CalculatorFailure("Could not verify Calculator. Try Standard mode. The local answer is shown below."); }
    }

    async Task EnterAsync(Calculation calculation, CancellationToken token)
    {
        var before = windows.Find("Calculator").ToHashSet();
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "calc.exe"))
            { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory });
        AppWindow? target = null;
        AutomationElement? root = null, display = null;
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(160, token);
            var fresh = windows.Find("Calculator").Where(w => !before.Contains(w)).ToArray();
            if (fresh.Length > 1) throw new CalculatorFailure("Multiple new Calculator windows appeared. No buttons were pressed.");
            if (fresh.Length != 1) continue;
            target = fresh[0];
            try
            {
                root = AutomationElement.FromHandle(target.Handle);
                display = Find(root, "CalculatorResults");
                if (display != null && Find(root, "equalButton") != null) break;
            }
            catch (ElementNotAvailableException) { display = null; }
        }
        if (target == null) throw new CalculatorFailure("No new Calculator window was available. Existing calculations were left alone.");
        if (root == null || display == null || !Matches(display, 0))
            throw new CalculatorFailure("Use a fresh Calculator window in Standard mode. No buttons were pressed.");
        string sequence = calculation.NumberOnly ? calculation.Keys : calculation.Keys + "=";
        var controls = new Dictionary<char, InvokePattern>();
        foreach (char key in sequence.Distinct())
        {
            token.ThrowIfCancellationRequested();
            var button = Find(root, Button(key));
            if (button == null || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
                throw new CalculatorFailure("Calculator buttons were unavailable. Switch to Standard mode and try again.");
            controls[key] = (InvokePattern)pattern;
        }
        if (!Matches(display, 0)) throw new CalculatorFailure("Calculator changed during preparation. No buttons were pressed.");
        foreach (char key in sequence)
        {
            token.ThrowIfCancellationRequested();
            windows.State(target);
            token.ThrowIfCancellationRequested();
            controls[key].Invoke();
            await Task.Delay(75, token);
        }
        for (int i = 0; i < 20; i++)
        {
            if (Matches(display, calculation.Answer)) return;
            await Task.Delay(100, token);
        }
        throw new CalculatorFailure("Calculator did not show the expected result. Check the expression and local answer below.");
    }
}
