namespace FileView.Services
{
    internal static class ExceptionExtensions
    {
        /// <summary>
        /// Logs an exception to the extension output pane. Logging must never take down
        /// the extension, so failures inside the logger itself are ignored.
        /// </summary>
        public static void LogError(this Exception ex)
        {
            try
            {
                _ = ex.LogAsync();
            }
            catch
            {
            }
        }
    }
}
