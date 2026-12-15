namespace Glimpse.Adapters.Imaging;

/// <summary>A template image is missing, unreadable, unsupported or invalid. Mapped to a finder failure, never to no-match.</summary>
public class TemplateException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class TemplateCacheLimitException(string message) : TemplateException(message);

public sealed class FrameNotSupportedException(string message) : Exception(message);
