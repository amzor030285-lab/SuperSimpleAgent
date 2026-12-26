using System;

namespace ShellTools
{
    internal class Program
    {
        static int Main(string[] args)
        {
            return ToolHelper.RunToolMain(args, (toolName, argumentsJson) =>
            {
                switch (toolName)
                {
                    case "run_shell_command":
                        {
                            string command = ToolHelper.GetRequiredArg(argumentsJson, "command");

                            // When the CLI bound this command through the exec
                            // auto-reviewer, re-verify the executable against
                            // the reviewed path/hash before spawning: a file
                            // changed since approval must not run.
                            string bound = ToolHelper.GetOptionalArg(argumentsJson, "__execBinding");
                            if (!string.IsNullOrEmpty(bound))
                            {
                                string[] parts = bound.Split('|');
                                if (parts.Length != 2)
                                {
                                    return new ToolResult(
                                        "error: exec binding verification failed: malformed __execBinding", 1);
                                }
                                string verifyReason;
                                if (!ExecBinding.Verify(command, AppDomain.CurrentDomain.BaseDirectory,
                                    parts[0], parts[1], out verifyReason))
                                {
                                    return new ToolResult(
                                        "error: exec binding verification failed: " + verifyReason, 1);
                                }
                            }
                            // The per-call "encoding" argument wins over the configured
                            // outputEncoding option, which stays the default so existing
                            // setups keep working.
                            string requested = ToolHelper.GetOptionalArg(argumentsJson, "encoding");
                            if (string.IsNullOrEmpty(requested))
                                requested = ToolHelper.GetConfiguredOutputEncodingName();

                            int exitCode;
                            string output = ToolHelper.ExecuteProcessDecoded(
                                "cmd.exe", "/s /c " + command, requested, out exitCode);
                            return new ToolResult(output, exitCode);
                        }

                    default:
                        return new ToolResult("error: unknown tool '" + toolName + "'.", 1);
                }
            });
        }
    }
}
