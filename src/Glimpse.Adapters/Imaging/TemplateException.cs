namespace Glimpse.Adapters.Imaging;

/// <summary>A template image is missing, unreadable, unsupported or invalid. Mapped to a finder failure, never to no-match.</summary>
public class TemplateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Loading a template would exceed the per-run decoded-template cache limit.</summary>
public sealed class TemplateCacheLimitException(string message) : TemplateException(message);

/// <summary>The frame passed to a finder cannot be matched (for example it has non-opaque alpha).</summary>
public sealed class FrameNotSupportedException(string message) : Exception(message);
