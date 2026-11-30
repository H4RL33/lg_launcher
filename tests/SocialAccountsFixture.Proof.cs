#nullable enable

using System;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal sealed partial class SocialAccountsFixture
{
    private const int FixtureProofStages = 32;
    private const int FixtureProofLifetimeSeconds = 120;
    private const string FixtureProofSeed = "00112233445566778899aabbccddeeff";
    private readonly Dictionary<string, FixtureProofChallenge> _proofChallenges = new(StringComparer.Ordinal);
    private TaskCompletionSource? _proofSubmissionGate;

    private sealed record FixtureProofChallenge(string Action, string? Uin, DateTimeOffset ExpiresAt);

    internal bool RequireProofOfWork { get; init; }

    internal TaskCompletionSource HoldNextProofSubmission()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _proofSubmissionGate, gate, null) != null)
            throw new InvalidOperationException("The fixture already has a pending proof submission gate.");
        return gate;
    }

    private HttpResponseMessage IssueProofChallenge(JsonDocument? document, DateTimeOffset now)
    {
        var fields = ReadFields(document, "action", "uin");
        var action = fields?.GetValueOrDefault("action");
        var uin = fields?.GetValueOrDefault("uin");
        var valid = action switch
        {
            "reserve" => fields?.Count == 1,
            "signin" => fields?.Count == 2 && uin is { Length: 16 } && CanonicalUin(uin) == uin,
            _ => false
        };
        if (!valid || action is null) return Error(HttpStatusCode.UnprocessableEntity, "invalid_challenge_request");

        foreach (var entry in _proofChallenges)
            if (entry.Value.ExpiresAt <= now)
                _proofChallenges.Remove(entry.Key);
        if (_proofChallenges.Count >= 64) return Unavailable();

        var expiresAt = now.AddSeconds(FixtureProofLifetimeSeconds);
        Span<byte> payload = stackalloc byte[24];
        Convert.FromHexString(FixtureProofSeed).CopyTo(payload);
        BinaryPrimitives.WriteInt64LittleEndian(payload[16..], expiresAt.ToUnixTimeMilliseconds());
        var signature = RandomNumberGenerator.GetBytes(32);
        var challenge = Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(signature);
        _proofChallenges.Add(challenge, new(action, uin, expiresAt));
        return Json(HttpStatusCode.OK, new
        {
            version = 1,
            challenge,
            seed = FixtureProofSeed,
            threshold = ulong.MaxValue.ToString(CultureInfo.InvariantCulture),
            stages = FixtureProofStages,
            expiresIn = FixtureProofLifetimeSeconds
        });
    }

    private bool VerifyProof(JsonDocument? document, string action, string? uin, DateTimeOffset now)
    {
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root ||
            !root.TryGetProperty("proof", out var proof) || proof.ValueKind != JsonValueKind.Object ||
            !proof.TryGetProperty("challenge", out var challenge) || challenge.ValueKind != JsonValueKind.String ||
            !proof.TryGetProperty("stamps", out var stamps) || stamps.ValueKind != JsonValueKind.Array ||
            stamps.GetArrayLength() != FixtureProofStages || proof.EnumerateObject().Count() != 2 ||
            challenge.GetString() is not { } token || !_proofChallenges.TryGetValue(token, out var entry) ||
            entry.Action != action || entry.Uin != uin || entry.ExpiresAt <= now)
        {
            return false;
        }

        Span<byte> message = stackalloc byte[60];
        Span<byte> digest = stackalloc byte[32];
        message.Clear();
        Convert.FromHexString(FixtureProofSeed).CopyTo(message);
        uint stage = 0;
        foreach (var stamp in stamps.EnumerateArray())
        {
            if (stamp.ValueKind != JsonValueKind.String || stamp.GetString() is not { Length: 16 } text ||
                !text.All(char.IsAsciiHexDigitLower) || !ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var counter))
            {
                return false;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(message[16..20], stage++);
            BinaryPrimitives.WriteUInt64LittleEndian(message[52..60], counter);
            SHA256.HashData(message, digest);
            if (BinaryPrimitives.ReadUInt64LittleEndian(digest) == ulong.MaxValue) return false;
            digest.CopyTo(message[20..52]);
        }

        return _proofChallenges.Remove(token);
    }
}
