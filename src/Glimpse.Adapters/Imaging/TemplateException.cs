namespace Glimpse.Adapters.Imaging;

public class TemplateException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class TemplateCacheLimitException(string message) : TemplateException(message);

public sealed class FrameNotSupportedException(string message) : Exception(message);
