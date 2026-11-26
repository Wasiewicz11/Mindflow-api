using System.Net;

namespace Mindflow.Api.Exceptions;

public class ConflictException(string message) : ApiException(message, (int)HttpStatusCode.Conflict);
