using System.Net.Http.Headers;
using System.Text;
using Siren.Core.Tts;
using Xunit;

namespace Siren.Tests;

public sealed class AwsSigV4SignerTests
{
    [Fact]
    public void ProducesExactReferenceCanonicalSigV4Signature()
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
            "b66e750e74f6d36431705622c9f43d72731c6770f2eba96c50aed57484ee28e2",
            req.Headers.GetValues("X-Amz-Content-Sha256").Single());

        var auth = req.Headers.GetValues("Authorization").Single();
        Assert.Equal(
            "AWS4-HMAC-SHA256 Credential=AKIAEXAMPLE123456/20261230/us-east-1/polly/aws4_request, SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date;x-amz-security-token, Signature=730a4535c992f7047266e91bcab0855976610686008ea78d427a99b7e5d7a966",
            auth);
    }

    [Theory]
    [InlineData("us-east-1\r\n", "polly", "AKIA1", null)]
    [InlineData("us-east-1", "polly\n", "AKIA1", null)]
    [InlineData("us-east-1", "polly", "AKIA1\nX-Inject: 1", null)]
    [InlineData("us-east-1", "polly", "AKIA1", "tok\ren")]
    public void Adversarial_RejectsDelimiterAndControlInjection(
        string region,
        string service,
        string accessKeyId,
        string? sessionToken)
    {
        var payload = Encoding.UTF8.GetBytes("{}");
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri("https://polly.us-east-1.amazonaws.com/v1/speech"))
        {
            Content = new ByteArrayContent(payload),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        Assert.Throws<ArgumentException>(() => AwsSigV4Signer.SignRequest(
            req,
            payload,
            region,
            service,
            accessKeyId,
            "secret",
            sessionToken,
            DateTimeOffset.UtcNow));
    }
}
