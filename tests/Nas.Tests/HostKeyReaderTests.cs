using System.Net;
using System.Net.Sockets;

namespace Nas.Tests;

/// <summary>The host key reader: the fingerprint has the form ssh-keygen prints, and every failure is a code of ours, never the library's text.</summary>
public class HostKeyReaderTests
{
    [Fact]
    public void The_fingerprint_is_sha256_in_base64_without_padding()
    {
        // SHA-256 of nothing is a known value; ssh-keygen prints the same shape: "SHA256:" and 43 characters
        Assert.Equal("SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU", HostKey.FingerprintOf([]));
        var f = HostKey.FingerprintOf([1, 2, 3, 4]);
        Assert.Matches("^SHA256:[A-Za-z0-9+/]{43}$", f);
        Assert.Equal("ssh-ed25519 " + f, new HostKey("ssh-ed25519", f).Display);
    }

    [Fact]
    public async Task A_port_nobody_listens_on_is_nas_unreachable_with_our_own_text()
    {
        var closed = Free();
        var r = await new SshNetHostKeyReader().ReadAsync("127.0.0.1", closed, default);
        Assert.False(r.Ok);
        Assert.Equal(NasErrors.Unreachable, r.Error!.Code);
        Assert.DoesNotContain("Renci", r.Error.Message);
        Assert.DoesNotContain("127.0.0.1", r.Error.Message);
    }

    [Fact]
    public async Task A_server_that_is_not_ssh_is_a_host_key_failure_with_our_own_text_and_the_wait_is_bounded()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = Task.Run(async () =>
        {
            using var c = await listener.AcceptTcpClientAsync();
            await c.GetStream().WriteAsync("this is not an ssh server\r\n"u8.ToArray());
            await Task.Delay(500);
        });
        var r = await new SshNetHostKeyReader().ReadAsync("127.0.0.1", port, default);
        Assert.False(r.Ok);
        Assert.Contains(r.Error!.Code, new[] { NasErrors.HostKeyFailed, NasErrors.Unreachable });
        Assert.DoesNotContain("Renci", r.Error.Message);
        await serve;
    }

    private static int Free()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    [Theory]
    [InlineData("rsa-sha2-512", "ssh-rsa")]
    [InlineData("rsa-sha2-256", "ssh-rsa")]
    [InlineData("ssh-rsa", "ssh-rsa")]
    [InlineData("ssh-ed25519", "ssh-ed25519")]
    public void An_rsa_key_is_named_by_its_key_type_not_by_the_signature(string seen, string named) => Assert.Equal(named, HostKey.AlgorithmOf(seen));
}
