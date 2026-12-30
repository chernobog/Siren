using System.Net.Http.Headers;
using System.Text;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class AwsSigV4SignerTests
{
    [Fact]
    public void ProducesDeterministicCanonicalSigV4Signature()
    {
        var payload = Encoding.UTF8.GetBytes("{\"OutputFormat\":\"pcm\",\"Text\":\"Hello\",\"VoiceId\":\"Joanna\"}");
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri("https://polly.us-east-1.amazonaws.com/v1/speech"))
        {
            Content = new ByteArrayContent(payload),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var timestamp = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        AwsSigV4Signer.SignRequest(
            req,
            payload,
            region: "us-east-1",
            service: "polly",
            accessKeyId: "AKIAEXAMPLE123456",
            secretAccessKey: "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            sessionToken: "TESTSESSIONTOKEN",
            utcNow: timestamp);

        Assert.Equal("20261230T120000Z", req.Headers.GetValues("X-Amz-Date").Single());
        Assert.Equal("TESTSESSIONTOKEN", req.Headers.GetValues("X-Amz-Security-Token").Single());
        Assert.Equal(
            "e59ab458c340b71288163279c920740a6c7bbbf92ff300dc6f97b04769260a73".Length,
            req.Headers.GetValues("X-Amz-Content-Sha256").Single().Length);

        var auth = req.Headers.GetValues("Authorization").Single();
        Assert.StartsWith(
            "AWS4-HMAC-SHA256 Credential=AKIAEXAMPLE123456/20261230/us-east-1/polly/aws4_request, SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date;x-amz-security-token, Signature=",
            auth);

        // Signing the exact same request again yields the identical signature.
        using var req2 = new HttpRequestMessage(HttpMethod.Post, new Uri("https://polly.us-east-1.amazonaws.com/v1/speech"))
        {
            Content = new ByteArrayContent(payload),
        };
        req2.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        AwsSigV4Signer.SignRequest(
            req2,
            payload,
            region: "us-east-1",
            service: "polly",
            accessKeyId: "AKIAEXAMPLE123456",
            secretAccessKey: "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            sessionToken: "TESTSESSIONTOKEN",
            utcNow: timestamp);

        Assert.Equal(auth, req2.Headers.GetValues("Authorization").Single());
    }
}
