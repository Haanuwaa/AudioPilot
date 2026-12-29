using System.Diagnostics;

namespace AudioPilot.Logging
{
    internal static class LifecycleFallbackDiagnostics
    {
        internal static string Format(
            string category,
            string message,
            string operation,
            Exception exception,
            Exception? loggingException = null)
        {
            // This text goes to trace listeners and stderr, outside the user's file logging policy.
            string diagnostic =
                $"{category} lifecycle fallback | operation={operation} message={message} exceptionType={exception.GetType().Name} exceptionMessage={Logger.FormatExceptionMessageForLog(exception, forceRedaction: true)}";

            if (loggingException != null)
            {
                diagnostic +=
                    $" loggingExceptionType={loggingException.GetType().Name} loggingExceptionMessage={Logger.FormatExceptionMessageForLog(loggingException, forceRedaction: true)}";
            }

            return diagnostic;
        }

        internal static void Write(
            string category,
            string message,
            string operation,
            Exception exception,
            Exception? loggingException = null,
            TextWriter? errorWriter = null)
        {
            string diagnostic = Format(category, message, operation, exception, loggingException);

            try
            {
                Trace.TraceWarning(diagnostic);
            }
            catch
            {
            }

            try
            {
                (errorWriter ?? Console.Error).WriteLine(diagnostic);
            }
            catch
            {
            }
        }
    }
}
