using System.Text;

namespace Stillroot.Core.Processes;

/// <summary>Builds a Windows command line that CommandLineToArgvW splits back into the same tokens.</summary>
public static class CommandLine
{
    public static string Build(string fileName, IReadOnlyList<string> arguments)
    {
        var sb = new StringBuilder();
        sb.Append('"').Append(fileName).Append('"');
        foreach (string argument in arguments)
        {
            sb.Append(' ');
            AppendArgument(sb, argument);
        }

        return sb.ToString();
    }

    /// <summary>A readable form for logs and dialogs: exe name and quoted tokens.</summary>
    public static string Display(string fileName, IReadOnlyList<string> arguments)
    {
        var sb = new StringBuilder(Path.GetFileName(fileName));
        foreach (string argument in arguments)
        {
            sb.Append(' ');
            AppendArgument(sb, argument);
        }

        return sb.ToString();
    }

    public static void AppendArgument(StringBuilder sb, string argument)
    {
        if (argument.Length != 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            sb.Append(argument);
            return;
        }

        sb.Append('"');
        int index = 0;
        while (index < argument.Length)
        {
            char c = argument[index++];
            if (c == '\\')
            {
                int backslashes = 1;
                while (index < argument.Length && argument[index] == '\\')
                {
                    index++;
                    backslashes++;
                }

                if (index == argument.Length)
                {
                    sb.Append('\\', backslashes * 2);
                }
                else if (argument[index] == '"')
                {
                    sb.Append('\\', (backslashes * 2) + 1).Append('"');
                    index++;
                }
                else
                {
                    sb.Append('\\', backslashes);
                }

                continue;
            }

            if (c == '"')
            {
                sb.Append('\\').Append('"');
                continue;
            }

            sb.Append(c);
        }

        sb.Append('"');
    }
}
