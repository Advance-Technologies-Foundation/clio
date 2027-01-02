using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageBaselineRequestIdentityTests {

	private const string Site = "https://site.example.com";

	private ICredentialContextAccessor _credentials;
	private PageBaselineRequestIdentity _identity;

	[SetUp]
	public void SetUp() {
		_credentials = Substitute.For<ICredentialContextAccessor>();
		_identity = new PageBaselineRequestIdentity(_credentials, new SessionTargetNormalizer());
	}

	[Test]
	[Description("A call without credentials of its own has no mark, so it is matched by its environment as before.")]
	public void Current_ShouldBeNull_WhenTheRequestBringsNoCredentials() {
		// Arrange
		_credentials.Current.Returns((CredentialContext)null);

		// Act
		string mark = _identity.Current;

		// Assert
		mark.Should().BeNull(because: "a registered environment is named by the call");
	}

	[TestCase("https://site.example.com/")]
	[TestCase("https://site.example.com/0")]
	[TestCase("https://site.example.com/0/")]
	[TestCase("https://SITE.example.com:443")]
	[Description("The same site has the same mark however its address is written.")]
	public void Current_ShouldStayTheSame_WhenTheAddressIsWrittenInAnotherWay(string address) {
		// Act
		string mark = MarkOf(address, CredentialMaterial.FromLoginPassword("reader", "one"));

		// Assert
		mark.Should().Be(MarkOf(Site, CredentialMaterial.FromLoginPassword("reader", "one")),
			because: $"'{address}' is the same site");
	}

	[TestCase("https://other.example.com")]
	[TestCase("http://site.example.com")]
	[TestCase("https://site.example.com:8443")]
	[TestCase("https://site.example.com/second")]
	[TestCase("https://site.example.com/10")]
	[TestCase("https://site.example.com?site=2")]
	[Description("Another site has another mark, also when the same person signs in there and the pages have the same names.")]
	public void Current_ShouldDiffer_WhenTheSiteIsAnotherOne(string address) {
		// Act
		string mark = MarkOf(address, CredentialMaterial.FromLoginPassword("reader", "one"));

		// Assert
		mark.Should().NotBe(MarkOf(Site, CredentialMaterial.FromLoginPassword("reader", "one")),
			because: $"what was read on {Site} says nothing about '{address}'");
	}

	[Test]
	[Description("A person keeps the mark after a password change, another person has another one.")]
	public void Current_ShouldFollowTheLogin_WhenTheRequestSignsInWithAPassword() {
		// Act
		string mark = MarkOf(Site, CredentialMaterial.FromLoginPassword("reader", "one"));
		string afterPasswordChange = MarkOf(Site, CredentialMaterial.FromLoginPassword("reader", "two"));
		string another = MarkOf(Site, CredentialMaterial.FromLoginPassword("writer", "one"));

		// Assert
		afterPasswordChange.Should().Be(mark, because: "it is the same person, and a password must not be checkable from the file");
		another.Should().NotBe(mark, because: "one person's read must not answer for another's save");
	}

	[TestCase("sub")]
	[TestCase("client_id")]
	[Description("A renewed access token of the same account keeps the mark, the token of another account has another one.")]
	public void Current_ShouldFollowTheAccount_WhenTheHostRenewsItsToken(string claim) {
		// Act
		string mark = MarkOf(Site, Token(claim, "account-1", "first"));
		string renewed = MarkOf(Site, Token(claim, "account-1", "second"));
		string another = MarkOf(Site, Token(claim, "account-2", "first"));

		// Assert
		renewed.Should().Be(mark, because: "a token lives shorter than the work on a page");
		another.Should().NotBe(mark, because: "one person's read must not answer for another's save");
	}

	[TestCase("opaque-1", "opaque-2")]
	[TestCase("a.b.c", "a.b.d")]
	[Description("A token that does not say whose it is stands for itself, so two of them never share a mark.")]
	public void Current_ShouldFollowTheToken_WhenItNamesNoAccount(string first, string second) {
		// Act
		string mark = MarkOf(Site, CredentialMaterial.FromAccessToken(first, "Bearer"));

		// Assert
		mark.Should().Be(MarkOf(Site, CredentialMaterial.FromAccessToken(first, "Bearer")), because: "it is the same token");
		mark.Should().NotBe(MarkOf(Site, CredentialMaterial.FromAccessToken(second, "Bearer")),
			because: "nothing says that the two belong to one person");
	}

	[Test]
	[Description("The mark is stored in a file, so nothing of the request can be read from it.")]
	public void Current_ShouldHideTheRequest_WhenItIsStored() {
		// Act
		string mark = MarkOf(Site, CredentialMaterial.FromLoginPassword("reader", "secret"));

		// Assert
		mark.Should().MatchRegex("^[0-9a-f]{64}$", because: "it is a digest and nothing else");
	}

	private string MarkOf(string address, CredentialMaterial credentials) {
		_credentials.Current.Returns(new CredentialContext(address, credentials, true, McpTransport.Http, true));
		return _identity.Current;
	}

	private static CredentialMaterial Token(string claim, string account, string id) =>
		CredentialMaterial.FromAccessToken(
			$"{Encode(new() { ["alg"] = "RS256" })}.{Encode(new() { ["iss"] = Site, [claim] = account, ["jti"] = id })}.{Encode(new() { ["s"] = id })}",
			"Bearer");

	private static string Encode(Dictionary<string, string> part) =>
		Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(part))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
