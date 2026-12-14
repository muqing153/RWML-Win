using Rwml.Win.Core.Properties;

namespace Rwml.Win.Core.Config;

/// <summary>
/// Saved desktop JVM sizes. Zero leaves the corresponding launch option unset.
/// Stored in <c>data\jvm-options.properties</c> with the same keys as RWML.
/// </summary>
public sealed class JvmSettings
{
    public JvmSettings(int maximumHeap, int initialHeap, int threadStack)
    {
        if (maximumHeap < 0 || initialHeap < 0 || threadStack < 0
            || (threadStack > 0 && threadStack < 256)
            || (maximumHeap > 0 && initialHeap > maximumHeap))
        {
            throw new ArgumentException("Invalid JVM memory sizes");
        }

        MaximumHeap = maximumHeap;
        InitialHeap = initialHeap;
        ThreadStack = threadStack;
    }

    public int MaximumHeap { get; }

    public int InitialHeap { get; }

    public int ThreadStack { get; }

    public static JvmSettings Default { get; } = new(0, 0, 0);

    public static string FileName => "jvm-options.properties";

    public static JvmSettings Parse(string? maximum, string? initial, string? stack) =>
        new(Size(maximum), Size(initial), Size(stack));

    public static JvmSettings Load(string file)
    {
        if (!File.Exists(file))
        {
            return Default;
        }

        try
        {
            var values = JavaProperties.LoadFile(file);
            return Parse(values.Get("maximumHeap", string.Empty), values.Get("initialHeap", string.Empty),
                values.Get("threadStack", string.Empty));
        }
        catch (Exception failure) when (failure is FormatException or ArgumentException or OverflowException)
        {
            throw new IOException("Cannot read JVM settings: " + file, failure);
        }
    }

    public void Save(string file)
    {
        var values = new JavaProperties();
        values.Set("maximumHeap", MaximumHeap.ToString(System.Globalization.CultureInfo.InvariantCulture));
        values.Set("initialHeap", InitialHeap.ToString(System.Globalization.CultureInfo.InvariantCulture));
        values.Set("threadStack", ThreadStack.ToString(System.Globalization.CultureInfo.InvariantCulture));
        values.Save(file, "RWML desktop JVM options");
    }

    public IReadOnlyList<string> Options()
    {
        var options = new List<string>(3);
        if (MaximumHeap != 0)
        {
            options.Add("-Xmx" + MaximumHeap + "m");
        }

        if (InitialHeap != 0)
        {
            options.Add("-Xms" + InitialHeap + "m");
        }

        if (ThreadStack != 0)
        {
            options.Add("-Xss" + ThreadStack + "k");
        }

        return options;
    }

    private static int Size(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        return value.Length == 0
            ? 0
            : int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
