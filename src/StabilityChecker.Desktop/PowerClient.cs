using System.IO.Pipes;
using System.Security.Principal;

namespace StabilityChecker.Desktop;

static class PowerClient
{
    internal static async Task<LimitReply> SendAsync(LimitRequest request)
    {
        var bytes = request.Encode();
        using var pipe = new NamedPipeClientStream(".", LimitRequest.Pipe, PipeAccessRights.ReadWrite,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await pipe.ConnectAsync(2500, timeout.Token).ConfigureAwait(false);
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner?.IsWellKnown(WellKnownSidType.LocalSystemSid) != true) throw new UnauthorizedAccessException();
        await pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
        var reply = new byte[LimitReply.Size];
        await pipe.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false);
        // Closing the connection acknowledges receipt to the server.
        return LimitReply.Parse(reply);
    }
}
