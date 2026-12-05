namespace ECert.Services;

/// <summary>
/// An uploaded file detached from the HTTP request. The opener returns a fresh stream on every
/// call, so a service can validate the content and then copy it without depending on <c>IFormFile</c>.
/// </summary>
public sealed record CourseUpload(string FileName, long Length, Func<Stream> OpenReadStream);
