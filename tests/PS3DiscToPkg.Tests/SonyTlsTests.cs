using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PS3DiscToPkg.Core;
using Xunit;

namespace PS3DiscToPkg.Tests;

public class SonyTlsTests
{
    private static X509Certificate2 Issue(string issuerCn, string subjectCn)
    {
        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest($"CN={issuerCn}", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = caReq.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(30));
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={subjectCn}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return req.Create(ca, DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(29), new byte[] { 1, 2, 3, 4 });
    }

    private static HttpRequestMessage Req(string host) => new(HttpMethod.Get, $"https://{host}/tpl/np/X/X-ver.xml");

    private const SslPolicyErrors ChainAndName = SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch;

    [Fact]
    public void AcceptsSonyIssuedCertificateForPlaystationHosts()
    {
        using var cert = Issue("SCEI DNAS Root 05", "*.np.dl.playstation.net");
        Assert.True(GameUpdates.ValidateCertificate(Req("a0.ww.np.dl.playstation.net"), cert, null, ChainAndName));
    }

    [Fact]
    public void RejectsSonyIssuerOnOtherHosts() =>
        Assert.False(GameUpdates.ValidateCertificate(Req("example.com"), Issue("SCEI DNAS Root 05", "example.com"), null, ChainAndName));

    [Fact]
    public void RejectsOtherIssuersOnSonyHosts() =>
        Assert.False(GameUpdates.ValidateCertificate(Req("a0.ww.np.dl.playstation.net"), Issue("Evil Root", "a0.ww.np.dl.playstation.net"), null,
            SslPolicyErrors.RemoteCertificateChainErrors));

    [Fact]
    public void ValidCertificatesAlwaysPass() =>
        Assert.True(GameUpdates.ValidateCertificate(Req("example.com"), Issue("Any", "example.com"), null, SslPolicyErrors.None));

    [Theory]
    [InlineData("b0.ww.np.dl.playstation.net", true)]
    [InlineData("zeus.dl.playstation.net", true)]
    [InlineData("playstation.net.evil.com", false)]
    [InlineData("evilplaystation.net", false)]
    public void PackageHostRestriction(string host, bool allowed) => Assert.Equal(allowed, GameUpdates.IsAllowedPackageHost(host));

    [Fact]
    public void ListIgnoresPackagesFromOtherHosts()
    {
        var xml = """
            <titlepatch titleid="BLUS30443"><tag name="t">
              <package version="01.01" size="1" sha1sum="a" url="http://b0.ww.np.dl.playstation.net/tppkg/a.pkg"/>
              <package version="01.02" size="1" sha1sum="b" url="http://evil.example.com/b.pkg"/>
            </tag></titlepatch>
            """;
        Assert.Equal(new[] { "01.01" }, GameUpdates.ParseVersionXml(xml).Select(p => p.Version));
    }
}

public class UpdateListParsingTests
{
    [Fact]
    public void WebPageIsNotTreatedAsNoUpdates() =>
        Assert.Throws<FormatException>(() => GameUpdates.ParseVersionXmlDetailed("<html><body>Access denied</body></html>"));

    [Fact]
    public void GarbageIsNotTreatedAsNoUpdates() =>
        Assert.Throws<FormatException>(() => GameUpdates.ParseVersionXmlDetailed("Service temporarily unavailable"));

    [Fact]
    public void ByteOrderMarkAndNestedElementsAreHandled()
    {
        var xml = "﻿<?xml version=\"1.0\"?><titlepatch status=\"alive\" titleid=\"BLUS31156\"><tag name=\"BLUS31156_T28\">" +
                  "<package version=\"01.27\" size=\"5\" sha1sum=\"ab\" url=\"http://b0.ww.np.dl.playstation.net/a.pkg\" ps3_system_ver=\"04.8100\" drm_type=\"local\">" +
                  "<paramsfo><TITLE>Grand Theft Auto V</TITLE></paramsfo></package></tag></titlepatch>";
        var (pkgs, listed) = GameUpdates.ParseVersionXmlDetailed(xml);
        Assert.Equal(1, listed);
        Assert.Equal("01.27", Assert.Single(pkgs).Version);
    }

    [Fact]
    public void AlternativeUrlElementIsUsedWhenMainUrlIsNotAllowed()
    {
        var xml = "<titlepatch titleid=\"X\"><tag name=\"t\"><package version=\"01.01\" size=\"1\" sha1sum=\"a\" url=\"http://mirror.example.com/a.pkg\">" +
                  "<url url=\"http://b0.ww.np.dl.playstation.net/a.pkg\" size=\"2\" sha1sum=\"b\"/></package></tag></titlepatch>";
        var p = Assert.Single(GameUpdates.ParseVersionXml(xml));
        Assert.Equal("http://b0.ww.np.dl.playstation.net/a.pkg", p.Url);
        Assert.Equal(2, p.Size);
        Assert.Equal("b", p.Sha1);
    }
}
