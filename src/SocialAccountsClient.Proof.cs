#nullable enable

using System;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal sealed partial class SocialAccountsClient
{
    internal const int ProofStages = 32;
    private const int ProofSeedBytes = 16;
    private const int ProofPayloadCharacters = 32;
    private const int ProofSignatureCharacters = 43;
    private const int ProofMaxLifetimeSeconds = 120;
    private const ulong ProofMinimumThreshold = 7_000_000_000_000;
    private const int ProofCancellationInterval = 4096;

    [JsonNumberHandling(JsonNumberHandling.Strict)]
    private sealed record ProofChallenge(int Version, string Challenge, string Seed, string Threshold, int Stages, int ExpiresIn);
    private sealed record AccountProof(string Challenge, string[] Stamps);

    private async Task<AccountProof?> SolveRequestedProof(string action, string? uin, IProgress<int>? progress, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        ProofChallenge challenge;
        try
        {
            object body = uin is null ? new { action } : new { action, uin };
            using var response = await Send(HttpMethod.Post, "v1/challenges", HttpStatusCode.OK, token, body: body).ConfigureAwait(false);
            challenge = await Read<ProofChallenge>(response, token).ConfigureAwait(false);
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (challenge.Version != 1 || challenge.Stages != ProofStages || challenge.ExpiresIn is < 1 or > ProofMaxLifetimeSeconds ||
            !TryReadChallengeSeed(challenge.Challenge, challenge.Seed, out var seed) ||
            !TryProofThreshold(challenge.Threshold, out var threshold))
        {
            throw new InvalidDataException("The service returned an invalid verification challenge.");
        }

        var remaining = TimeSpan.FromSeconds(challenge.ExpiresIn) - Stopwatch.GetElapsedTime(started);
        token.ThrowIfCancellationRequested();
        if (remaining <= TimeSpan.Zero) throw new SocialAccountException(HttpStatusCode.Conflict, retryAfter: null);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(remaining);
        try
        {
            var stamps = await Task.Run(() => SolveProof(seed, threshold, progress, deadline.Token), deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return new AccountProof(challenge.Challenge, stamps);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new SocialAccountException(HttpStatusCode.Conflict, retryAfter: null);
        }
    }

    private static bool TryReadChallengeSeed(string? token, string? seedHex, out byte[] seed)
    {
        seed = [];
        if (token is not { Length: ProofPayloadCharacters + 1 + ProofSignatureCharacters } ||
            token[ProofPayloadCharacters] != '.' ||
            seedHex is not { Length: ProofSeedBytes * 2 } || !seedHex.All(char.IsAsciiHexDigitLower))
        {
            return false;
        }

        var encodedPayload = token.AsSpan(0, ProofPayloadCharacters);
        var signature = token.AsSpan(ProofPayloadCharacters + 1);
        Span<byte> payload = stackalloc byte[ProofSeedBytes + sizeof(ulong)];
        if (!Base64Url.IsValid(signature, out var signatureBytes) || signatureBytes != SHA256.HashSizeInBytes ||
            !Base64Url.IsValid(encodedPayload) || !Base64Url.TryDecodeFromChars(encodedPayload, payload, out var payloadBytes) ||
            payloadBytes != payload.Length)
        {
            return false;
        }

        seed = Convert.FromHexString(seedHex);
        return payload[..ProofSeedBytes].SequenceEqual(seed);
    }

    private static bool TryProofThreshold(string? value, out ulong threshold)
    {
        threshold = 0;
        return value is { Length: > 0 and <= 20 } && value[0] != '0' && value.All(char.IsAsciiDigit) &&
            ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out threshold) && threshold >= ProofMinimumThreshold;
    }

    private static string[] SolveProof(byte[] seed, ulong threshold, IProgress<int>? progress, CancellationToken token)
    {
        const int StageOffset = ProofSeedBytes;
        const int PreviousDigestOffset = StageOffset + sizeof(uint);
        const int CounterOffset = PreviousDigestOffset + SHA256.HashSizeInBytes;
        Span<byte> input = stackalloc byte[CounterOffset + sizeof(ulong)];
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        input.Clear();
        seed.CopyTo(input);

        var stamps = new string[ProofStages];
        token.ThrowIfCancellationRequested();
        progress?.Report(0);
        for (var stage = 0; stage < ProofStages; stage++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(input[StageOffset..], (uint)stage);
            for (ulong counter = 0; ; counter++)
            {
                if ((counter & (ProofCancellationInterval - 1)) == 0) token.ThrowIfCancellationRequested();
                BinaryPrimitives.WriteUInt64LittleEndian(input[CounterOffset..], counter);
                SHA256.HashData(input, digest);
                if (BinaryPrimitives.ReadUInt64LittleEndian(digest) >= threshold) continue;

                stamps[stage] = counter.ToString("x16", CultureInfo.InvariantCulture);
                digest.CopyTo(input[PreviousDigestOffset..]);
                break;
            }
            progress?.Report(stage + 1);
        }
        return stamps;
    }
}
