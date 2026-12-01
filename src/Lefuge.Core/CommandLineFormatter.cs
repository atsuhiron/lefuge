using System.Text;

namespace Lefuge.Core;

/// <summary>Renders an argument list as a single command line the user can paste into a terminal.</summary>
public static class CommandLineFormatter
{
    public static string Format(string executable, IEnumerable<string> arguments)
    {
        var sb = new StringBuilder(Quote(executable));
        foreach (var arg in arguments)
        {
            sb.Append(' ');
            sb.Append(Quote(arg));
        }
        return sb.ToString();
    }

    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"', '&', '|', '<', '>', '^', ';', '\'']) < 0)
            return arg;
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }
}
