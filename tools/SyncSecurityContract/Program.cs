using System.Globalization;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SyncSecurityContract;

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

string command = args.FirstOrDefault() ?? "validate";
string root = args.Skip(1).FirstOrDefault() ?? FindRepositoryRoot();
try
{
    return command switch
    {
        "init" => ContractRunner.Initialize(root),
        "generate" => ContractRunner.Generate(root),
        "validate" => ContractRunner.Validate(root),
        "all" => ContractRunner.Initialize(root, allowExisting: true) | ContractRunner.Generate(root) | ContractRunner.Validate(root),
        _ => throw new ArgumentException("Usage: SyncSecurityContract [init|generate|validate|all] [repository-root]")
    };
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Sync Security validation failed: {exception.GetType().Name}: {exception.Message}");
    return 1;
}

static string FindRepositoryRoot()
{
    DirectoryInfo? directory = new(AppContext.BaseDirectory);
    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md"))) return directory.FullName;
        directory = directory.Parent;
    }
    throw new DirectoryNotFoundException("Repository root not found.");
}

internal static class ContractRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private const string ProtocolDirectory = "sync-security/v1";

    private static readonly string[] KeyNames =
    [
        "initiatorIdentity", "responderIdentity", "initiatorEphemeral", "responderEphemeral", "sessionInitiatorEphemeral", "sessionResponderEphemeral",
        "pairingRecoveryInitiatorIdentity", "pairingRecoveryResponderIdentity", "pairingRecoveryInitiatorEphemeral", "pairingRecoveryResponderEphemeral",
        "sessionRecoveryInitiatorEphemeral", "sessionRecoveryResponderEphemeral"
    ];

    internal static int Initialize(string root, bool allowExisting = false)
    {
        string path = Path.Combine(root, ProtocolDirectory, "vectors", "test-key-material.json");
        JsonObject document;
        JsonObject keys;
        bool existed = File.Exists(path);
        if (existed)
        {
            document = ReadObject(path);
            keys = document["keys"]?.AsObject() ?? throw new InvalidDataException("keys missing");
            if (!allowExisting) throw new InvalidOperationException("Test key material already exists; refusing to overwrite fixed vectors.");
        }
        else
        {
            keys = new JsonObject();
            document = new JsonObject
            {
                ["testOnly"] = true,
                ["containsSecretMaterial"] = true,
                ["warning"] = "TEST VECTOR KEYS ONLY. NEVER USE IN A PRODUCT OR LOG.",
                ["keys"] = keys
            };
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        int added = 0;
        foreach (string name in KeyNames)
        {
            if (keys.ContainsKey(name)) continue; // never rotate an existing fixed vector key
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            ECParameters p = key.ExportParameters(true);
            keys[name] = new JsonObject { ["curve"] = "P-256", ["d"] = SecurityCrypto.B64(p.D!), ["x"] = SecurityCrypto.B64(p.Q.X!), ["y"] = SecurityCrypto.B64(p.Q.Y!) };
            added++;
        }
        if (added == 0) return 0;
        WriteText(path, document.ToJsonString(JsonOptions) + "\n");
        Console.WriteLine($"Added {added} fixed P-256 test keys (test-only vector material).");
        return 0;
    }

    internal static int Generate(string root)
    {
        string baseDir = Path.Combine(root, ProtocolDirectory);
        string vectorPath = Path.Combine(baseDir, "vectors", "pairing-session-vector.json");
        Dictionary<string, FixtureWorld> worlds = LoadWorlds(Path.Combine(baseDir, "vectors", "test-key-material.json"));
        VectorKeys keys = worlds["primary"].Keys;
        VectorInputs input = worlds["primary"].Inputs;
        byte[] pairingTranscript = SecurityCrypto.PairingTranscript(keys, input);
        byte[] pairingHash = SHA256.HashData(pairingTranscript);
        byte[] pairingSecretA = SecurityCrypto.SharedSecret(keys.InitiatorEphemeral.Private, SecurityCrypto.ExportX963(keys.ResponderEphemeral.Public));
        byte[] pairingSecretB = SecurityCrypto.SharedSecret(keys.ResponderEphemeral.Private, SecurityCrypto.ExportX963(keys.InitiatorEphemeral.Public));
        Require(pairingSecretA.SequenceEqual(pairingSecretB), "ECDH pairing agreement mismatch");
        DerivedPairing pairing = SecurityCrypto.DerivePairing(pairingSecretA, pairingHash);
        byte[] initiatorConfirmationMac = SecurityCrypto.ConfirmationMac(pairing.InitiatorConfirmationKey, input.PairingId, pairingHash, 1);
        byte[] responderConfirmationMac = SecurityCrypto.ConfirmationMac(pairing.ResponderConfirmationKey, input.PairingId, pairingHash, 2);
        byte[] initiatorSignature = StableSignature(vectorPath, "pairing", "initiatorSignatureP1363", keys.InitiatorIdentity, pairingTranscript);
        byte[] responderSignature = StableSignature(vectorPath, "pairing", "responderSignatureP1363", keys.ResponderIdentity, pairingTranscript);

        byte[] sessionTranscript = SecurityCrypto.SessionTranscript(keys, input);
        byte[] sessionHash = SHA256.HashData(sessionTranscript);
        byte[] sessionSecretA = SecurityCrypto.SharedSecret(keys.SessionInitiatorEphemeral.Private, SecurityCrypto.ExportX963(keys.SessionResponderEphemeral.Public));
        byte[] sessionSecretB = SecurityCrypto.SharedSecret(keys.SessionResponderEphemeral.Private, SecurityCrypto.ExportX963(keys.SessionInitiatorEphemeral.Public));
        Require(sessionSecretA.SequenceEqual(sessionSecretB), "ECDH session agreement mismatch");
        DerivedSession session = SecurityCrypto.DeriveSession(sessionSecretA, sessionHash);
        byte[] sessionInitiatorSignature = StableSignature(vectorPath, "session", "initiatorSignatureP1363", keys.InitiatorIdentity, sessionTranscript);
        byte[] sessionResponderSignature = StableSignature(vectorPath, "session", "responderSignatureP1363", keys.ResponderIdentity, sessionTranscript);
        byte[] plaintext = Encoding.UTF8.GetBytes("ClipShelf secure frame test: 中文 😀\r\n");
        CipherResult cipher = SecurityCrypto.Encrypt(session.InitiatorToResponderKey, session.InitiatorToResponderNoncePrefix,
            session.SessionId, 1, 1, "textEvent", plaintext);

        Directory.CreateDirectory(Path.Combine(baseDir, "vectors"));
        WriteJson(vectorPath, new
        {
            vectorVersion = 1,
            testOnly = true,
            containsSecretMaterial = true,
            warning = "TEST VECTOR MATERIAL ONLY. NEVER USE THESE KEYS IN A PRODUCT.",
            inputs = new
            {
                securityProtocolVersion = 1, syncProtocolVersion = 1,
                initiatorDeviceId = input.InitiatorDeviceId, responderDeviceId = input.ResponderDeviceId,
                pairingId = SecurityCrypto.B64(input.PairingId), initiatorNonce = SecurityCrypto.B64(input.InitiatorNonce), responderNonce = SecurityCrypto.B64(input.ResponderNonce),
                sessionHandshakeId = SecurityCrypto.B64(input.SessionHandshakeId), sessionInitiatorNonce = SecurityCrypto.B64(input.SessionInitiatorNonce), sessionResponderNonce = SecurityCrypto.B64(input.SessionResponderNonce)
            },
            publicKeys = new
            {
                initiatorIdentity = SecurityCrypto.B64(SecurityCrypto.ExportX963(keys.InitiatorIdentity.Public)),
                responderIdentity = SecurityCrypto.B64(SecurityCrypto.ExportX963(keys.ResponderIdentity.Public)),
                initiatorPairingEphemeral = SecurityCrypto.B64(SecurityCrypto.ExportX963(keys.InitiatorEphemeral.Public)),
                responderPairingEphemeral = SecurityCrypto.B64(SecurityCrypto.ExportX963(keys.ResponderEphemeral.Public)),
                initiatorSessionEphemeral = SecurityCrypto.B64(SecurityCrypto.ExportX963(keys.SessionInitiatorEphemeral.Public)),
                responderSessionEphemeral = SecurityCrypto.B64(SecurityCrypto.ExportX963(keys.SessionResponderEphemeral.Public))
            },
            pairing = new
            {
                transcript = SecurityCrypto.B64(pairingTranscript), transcriptSha256 = Hex(pairingHash), rawEcdhSecret = SecurityCrypto.B64(pairingSecretA),
                initiatorSignatureP1363 = SecurityCrypto.B64(initiatorSignature), responderSignatureP1363 = SecurityCrypto.B64(responderSignature),
                sas = pairing.Sas, initiatorConfirmationKey = SecurityCrypto.B64(pairing.InitiatorConfirmationKey), responderConfirmationKey = SecurityCrypto.B64(pairing.ResponderConfirmationKey),
                initiatorConfirmationMac = SecurityCrypto.B64(initiatorConfirmationMac), responderConfirmationMac = SecurityCrypto.B64(responderConfirmationMac)
            },
            session = new
            {
                transcript = SecurityCrypto.B64(sessionTranscript), transcriptSha256 = Hex(sessionHash), rawEcdhSecret = SecurityCrypto.B64(sessionSecretA),
                initiatorSignatureP1363 = SecurityCrypto.B64(sessionInitiatorSignature), responderSignatureP1363 = SecurityCrypto.B64(sessionResponderSignature),
                sessionId = SecurityCrypto.B64(session.SessionId), initiatorToResponderKey = SecurityCrypto.B64(session.InitiatorToResponderKey),
                responderToInitiatorKey = SecurityCrypto.B64(session.ResponderToInitiatorKey),
                initiatorToResponderNoncePrefix = SecurityCrypto.B64(session.InitiatorToResponderNoncePrefix), responderToInitiatorNoncePrefix = SecurityCrypto.B64(session.ResponderToInitiatorNoncePrefix)
            },
            frame = new
            {
                direction = "initiatorToResponder", counter = 1, messageType = "textEvent", plaintextUtf8 = SecurityCrypto.B64(plaintext),
                nonce = SecurityCrypto.B64(cipher.Nonce), aad = SecurityCrypto.B64(cipher.Aad), ciphertext = SecurityCrypto.B64(cipher.Ciphertext), tag = SecurityCrypto.B64(cipher.Tag)
            }
        });

        ExecutableFixtureGenerator.Generate(baseDir, keys, input, pairing, session, pairingTranscript, pairingHash, initiatorSignature, responderSignature,
            sessionInitiatorSignature, sessionResponderSignature, cipher, worlds);
        CryptographicOperations.ZeroMemory(pairingSecretA); CryptographicOperations.ZeroMemory(pairingSecretB);
        CryptographicOperations.ZeroMemory(sessionSecretA); CryptographicOperations.ZeroMemory(sessionSecretB);
        CryptographicOperations.ZeroMemory(initiatorConfirmationMac); CryptographicOperations.ZeroMemory(responderConfirmationMac);
        Clear(pairing, session, keys);
        ClearWorlds(worlds);
        GenerateManifest(baseDir);
        Console.WriteLine("Generated security fixtures, vectors, and manifest.");
        return 0;
    }

    internal static int Validate(string root)
    {
        string baseDir = Path.Combine(root, ProtocolDirectory);
        var results = new List<object>();
        int passed = 0, failed = 0;
        void Check(string name, Action action)
        {
            try { action(); results.Add(new { name, passed = true }); passed++; }
            catch (Exception ex) { results.Add(new { name, passed = false, error = ex.Message }); failed++; }
        }

        Dictionary<string, FixtureWorld> worlds = LoadWorlds(Path.Combine(baseDir, "vectors", "test-key-material.json"));
        VectorKeys keys = worlds["primary"].Keys;
        VectorInputs input = worlds["primary"].Inputs;
        JsonObject vector = ReadObject(Path.Combine(baseDir, "vectors", "pairing-session-vector.json"));
        Check("manifest-byte-hashes", () => ValidateManifest(baseDir));
        Check("schema-contract-presence", () => ValidateSchemas(baseDir));
        Check("fixed-p256-public-encoding", () => Require(SecurityCrypto.ExportX963(keys.InitiatorIdentity.Public).Length == 65, "public key must be 65 bytes"));

        byte[] pt = SecurityCrypto.PairingTranscript(keys, input); byte[] ph = SHA256.HashData(pt);
        byte[] ps = SecurityCrypto.SharedSecret(keys.InitiatorEphemeral.Private, SecurityCrypto.ExportX963(keys.ResponderEphemeral.Public));
        DerivedPairing pd = SecurityCrypto.DerivePairing(ps, ph);
        Check("pairing-transcript-golden", () => EqualB64(vector, "pairing", "transcript", pt));
        Check("pairing-hash-golden", () => EqualString(vector, "pairing", "transcriptSha256", Hex(ph)));
        Check("pairing-ecdh-golden", () => EqualB64(vector, "pairing", "rawEcdhSecret", ps));
        Check("pairing-sas-golden", () => EqualString(vector, "pairing", "sas", pd.Sas));
        Check("pairing-initiator-confirmation-mac", () => EqualB64(vector, "pairing", "initiatorConfirmationMac", SecurityCrypto.ConfirmationMac(pd.InitiatorConfirmationKey, input.PairingId, ph, 1)));
        Check("pairing-responder-confirmation-mac", () => EqualB64(vector, "pairing", "responderConfirmationMac", SecurityCrypto.ConfirmationMac(pd.ResponderConfirmationKey, input.PairingId, ph, 2)));
        Check("pairing-initiator-signature", () => VerifyGoldenSignature(vector, "pairing", "initiatorSignatureP1363", keys.InitiatorIdentity, pt));
        Check("pairing-responder-signature", () => VerifyGoldenSignature(vector, "pairing", "responderSignatureP1363", keys.ResponderIdentity, pt));
        Check("pairing-signature-tamper", () => { byte[] changed = pt.ToArray(); changed[^1] ^= 1; Require(!SecurityCrypto.Verify(SecurityCrypto.ExportX963(keys.InitiatorIdentity.Public), changed, SecurityCrypto.FromB64(vector["pairing"]!["initiatorSignatureP1363"]!.GetValue<string>())), "tamper accepted"); });

        byte[] st = SecurityCrypto.SessionTranscript(keys, input); byte[] sh = SHA256.HashData(st);
        byte[] ss = SecurityCrypto.SharedSecret(keys.SessionInitiatorEphemeral.Private, SecurityCrypto.ExportX963(keys.SessionResponderEphemeral.Public));
        DerivedSession sd = SecurityCrypto.DeriveSession(ss, sh);
        Check("session-transcript-golden", () => EqualB64(vector, "session", "transcript", st));
        Check("session-hash-golden", () => EqualString(vector, "session", "transcriptSha256", Hex(sh)));
        Check("session-id-golden", () => EqualB64(vector, "session", "sessionId", sd.SessionId));
        Check("direction-key-separation", () => Require(!sd.InitiatorToResponderKey.SequenceEqual(sd.ResponderToInitiatorKey), "direction keys equal"));
        Check("direction-nonce-separation", () => Require(!sd.InitiatorToResponderNoncePrefix.SequenceEqual(sd.ResponderToInitiatorNoncePrefix), "nonce prefixes equal"));
        Check("session-initiator-signature", () => VerifyGoldenSignature(vector, "session", "initiatorSignatureP1363", keys.InitiatorIdentity, st));
        Check("session-responder-signature", () => VerifyGoldenSignature(vector, "session", "responderSignatureP1363", keys.ResponderIdentity, st));

        byte[] plaintext = SecurityCrypto.FromB64(vector["frame"]!["plaintextUtf8"]!.GetValue<string>());
        CipherResult expectedCipher = SecurityCrypto.Encrypt(sd.InitiatorToResponderKey, sd.InitiatorToResponderNoncePrefix, sd.SessionId, 1, 1, "textEvent", plaintext);
        Check("aes-gcm-ciphertext-golden", () => EqualB64(vector, "frame", "ciphertext", expectedCipher.Ciphertext));
        Check("aes-gcm-tag-golden", () => EqualB64(vector, "frame", "tag", expectedCipher.Tag));
        Check("aes-gcm-decrypt", () => Require(SecurityCrypto.Decrypt(sd.InitiatorToResponderKey, expectedCipher).SequenceEqual(plaintext), "decrypt mismatch"));
        Check("aes-gcm-ciphertext-tamper", () => ExpectAuthFailure(sd.InitiatorToResponderKey, expectedCipher with { Ciphertext = Flip(expectedCipher.Ciphertext) }));
        Check("aes-gcm-aad-tamper", () => ExpectAuthFailure(sd.InitiatorToResponderKey, expectedCipher with { Aad = Flip(expectedCipher.Aad) }));
        Check("aes-gcm-tag-tamper", () => ExpectAuthFailure(sd.InitiatorToResponderKey, expectedCipher with { Tag = Flip(expectedCipher.Tag) }));
        Check("aes-gcm-wrong-direction", () => ExpectAuthFailure(sd.ResponderToInitiatorKey, expectedCipher));
        Check("counter-zero-rejected", () => ExpectCrypto("counter_overflow", () => SecurityCrypto.Nonce(sd.InitiatorToResponderNoncePrefix, 0)));
        Check("counter-max-rejected", () => ExpectCrypto("counter_overflow", () => SecurityCrypto.Nonce(sd.InitiatorToResponderNoncePrefix, ulong.MaxValue)));
        Check("replay-window", ValidateReplayWindow);

        var fixtureExecutions = new List<FixtureExecution>();
        foreach (string path in Directory.EnumerateFiles(Path.Combine(baseDir, "fixtures", "valid"), "*.json"))
            Check("fixture-valid:" + Path.GetFileName(path), () => fixtureExecutions.Add(ValidateFixture(path, true, worlds)));
        foreach (string path in Directory.EnumerateFiles(Path.Combine(baseDir, "fixtures", "invalid"), "*.json"))
            Check("fixture-invalid:" + Path.GetFileName(path), () => fixtureExecutions.Add(ValidateFixture(path, false, worlds)));

        Check("recovery-material-independent", () => ValidateRecoveryIndependence(worlds));
        Check("recovery-fixtures-use-independent-messages", () => ValidateRecoveryFixtureMessages(baseDir));
        Check("endpoint-owns-only-local-private-keys", () => ValidateLocalKeyOwnership(worlds));

        Check("no-product-reference", () =>
        {
            string project = File.ReadAllText(Path.Combine(root, "tools", "SyncSecurityContract", "SyncSecurityContract.csproj"));
            Require(!project.Contains("ProjectReference", StringComparison.OrdinalIgnoreCase) && !project.Contains("PackageReference", StringComparison.OrdinalIgnoreCase), "validator must be standalone");
        });
        Check("test-key-warning", () => Require(ReadObject(Path.Combine(baseDir, "vectors", "test-key-material.json"))["testOnly"]?.GetValue<bool>() == true, "keys not marked test-only"));

        CryptographicOperations.ZeroMemory(ps); CryptographicOperations.ZeroMemory(ss);
        Clear(pd, sd, keys);
        ClearWorlds(worlds);
        string artifact = Path.Combine(root, "artifacts", "sync-security-v1-validation"); Directory.CreateDirectory(artifact);
        var report = new
        {
            securityProtocolVersion = 1, validatorVersion = "1.2.0", generatedAtUtc = DateTimeOffset.UtcNow,
            categories = new { cryptographicGoldenChecks = 24, referenceStateChecks = 3, executableFixtureChecks = fixtureExecutions.Count,
                validFixtureChecks = fixtureExecutions.Count(f => f.Accepted), invalidAttackChecks = fixtureExecutions.Count(f => !f.Accepted), staticContractChecks = 4 },
            total = passed + failed, passed, failed, results, fixtureExecutions
        };
        WriteJson(Path.Combine(artifact, "report.json"), report);
        WriteText(Path.Combine(artifact, "summary.md"), $"# Sync Security Protocol v1 validation\n\n- Total: {passed + failed}\n- Passed: {passed}\n- Failed: {failed}\n- Cryptographic golden checks: 24\n- Reference state checks: 3\n- Valid executable fixtures: {fixtureExecutions.Count(f => f.Accepted)}\n- Invalid executable attack fixtures: {fixtureExecutions.Count(f => !f.Accepted)}\n- Static contract checks: 4\n- Result: {(failed == 0 ? "PASS" : "FAIL")}\n");
        Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
        return failed == 0 ? 0 : 1;
    }

    private static FixtureExecution ValidateFixture(string path, bool expectedAccepted, IReadOnlyDictionary<string, FixtureWorld> worlds)
    {
        JsonObject root = ReadObject(path);
        bool accepted = root["expected"]?["accepted"]?.GetValue<bool>() ?? throw new InvalidDataException("fixture lacks expected.accepted");
        Require(accepted == expectedAccepted, "fixture directory and expectation disagree");
        string scenario = root["scenario"]?.GetValue<string>() ?? throw new InvalidDataException("fixture lacks scenario");
        Require(scenario.All(c => char.IsLower(c) || char.IsDigit(c) || c == '_'), "scenario must be stable lower_snake_case");
        FixtureExecution execution = ExecutableFixtureRunner.Execute(root, worlds);
        Require(execution.Accepted == expectedAccepted, $"{scenario}: executable outcome mismatch ({execution.ErrorCode})");
        RequireKeyHygiene(execution, scenario);
        if (expectedAccepted)
        {
            string finalState = root["expected"]?["finalState"]?.GetValue<string>() ?? throw new InvalidDataException("valid fixture lacks finalState");
            Require(execution.FinalState == finalState, $"{scenario}: final state {execution.FinalState}, expected {finalState}");
        }
        else
        {
            string expectedCode = root["expected"]?["errorCode"]?.GetValue<string>() ?? throw new InvalidDataException("invalid fixture lacks errorCode");
            Require(execution.ErrorCode == expectedCode, $"{scenario}: actual {execution.ErrorCode}, expected {expectedCode}");
            string finalState = root["expected"]?["finalState"]?.GetValue<string>() ?? throw new InvalidDataException("invalid fixture lacks finalState");
            bool pairingCleared = root["expected"]?["pairingMaterialsCleared"]?.GetValue<bool>() ?? throw new InvalidDataException("invalid fixture lacks pairingMaterialsCleared");
            bool sessionCleared = root["expected"]?["sessionMaterialsCleared"]?.GetValue<bool>() ?? throw new InvalidDataException("invalid fixture lacks sessionMaterialsCleared");
            Require(execution.FinalState == finalState, $"{scenario}: final state {execution.FinalState}, expected {finalState}");
            Require(execution.PairingMaterialsCleared == pairingCleared, $"{scenario}: pairing material clearance mismatch");
            Require(execution.SessionMaterialsCleared == sessionCleared, $"{scenario}: session material clearance mismatch");
            JsonObject repaired = ExecutableFixtureRunner.ApplyRepair(root);
            FixtureExecution repairedExecution = ExecutableFixtureRunner.Execute(repaired, worlds);
            Require(repairedExecution.Accepted, $"{scenario}: mutation repair did not restore acceptance ({repairedExecution.ErrorCode})");
            RequireKeyHygiene(repairedExecution, scenario + " (repaired)");
            execution = execution with { MutationRepairAccepted = true };
        }
        string text = File.ReadAllText(path);
        foreach (string forbidden in new[] { "privateKey", "sessionKey", "sharedSecret", "sasValue", "sasA", "sasB", "transcript\"", "C:\\", "D:\\" })
            Require(!text.Contains(forbidden, StringComparison.OrdinalIgnoreCase), "fixture leaks secret/path field: " + forbidden);
        return execution;
    }

    private static void ValidateSchemas(string baseDir)
    {
        string schemaDir = Path.Combine(baseDir, "schema");
        var requirements = new Dictionary<string, (string Type, string[] BodyFields)>(StringComparer.Ordinal)
        {
            ["pairing-offer.schema.json"] = ("pairingOffer", ["syncProtocolVersion", "pairingId", "initiatorDeviceId", "role", "initiatorIdentityPublicKey", "initiatorEphemeralPublicKey", "initiatorNonce", "expiresInSeconds"]),
            ["pairing-response.schema.json"] = ("pairingResponse", ["syncProtocolVersion", "pairingId", "initiatorDeviceId", "responderDeviceId", "initiatorRole", "responderRole", "initiatorIdentityPublicKey", "responderIdentityPublicKey", "initiatorEphemeralPublicKey", "responderEphemeralPublicKey", "initiatorNonce", "responderNonce", "responderSignature"]),
            ["pairing-confirmation.schema.json"] = ("pairingConfirmation", ["pairingId", "confirmerRole", "signature", "confirmationMac"]),
            ["pairing-cancel.schema.json"] = ("pairingCancel", ["pairingId", "cancellerRole"]),
            ["session-offer.schema.json"] = ("sessionOffer", ["syncProtocolVersion", "sessionHandshakeId", "initiatorDeviceId", "responderDeviceId", "initiatorIdentityPublicKey", "initiatorEphemeralPublicKey", "initiatorNonce", "initiatorSignature"]),
            ["session-response.schema.json"] = ("sessionResponse", ["syncProtocolVersion", "sessionHandshakeId", "initiatorDeviceId", "responderDeviceId", "initiatorIdentityPublicKey", "responderIdentityPublicKey", "initiatorEphemeralPublicKey", "responderEphemeralPublicKey", "initiatorNonce", "responderNonce", "responderSignature"]),
            ["session-finalize.schema.json"] = ("sessionFinalize", ["sessionHandshakeId", "initiatorSignature"]),
            ["secure-frame.schema.json"] = ("secureFrame", ["syncProtocolVersion", "innerMessageType", "sessionId", "direction", "counter", "ciphertext", "tag"]),
            ["error.schema.json"] = ("error", ["code", "message"])
        };
        HashSet<string> actualFiles = Directory.EnumerateFiles(schemaDir, "*.json").Select(Path.GetFileName).Cast<string>().ToHashSet(StringComparer.Ordinal);
        HashSet<string> expectedFiles = requirements.Keys.Append("envelope.schema.json").ToHashSet(StringComparer.Ordinal);
        Require(actualFiles.SetEquals(expectedFiles), "schema file set does not match parser message set");

        JsonObject envelope = ReadObject(Path.Combine(schemaDir, "envelope.schema.json"));
        Require(envelope["$schema"]?.GetValue<string>() == "https://json-schema.org/draft/2020-12/schema", "envelope is not Draft 2020-12");
        HashSet<string> refs = envelope["oneOf"]!.AsArray().Select(n => n!["$ref"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Require(refs.SetEquals(requirements.Keys), "envelope oneOf does not uniquely cover all message schemas");
        JsonObject defs = envelope["$defs"]!.AsObject();
        Require(defs["uuidV4"]!["pattern"]!.GetValue<string>().Contains("-4"), "UUID schema is not v4-specific");
        Require(defs["base64url16"]!["minLength"]!.GetValue<int>() == 22 && defs["base64url16"]!["maxLength"]!.GetValue<int>() == 22, "16-byte ID schema drift");
        Require(defs["base64url32"]!["minLength"]!.GetValue<int>() == 43 && defs["base64url32"]!["maxLength"]!.GetValue<int>() == 43, "32-byte field schema drift");
        Require(defs["p256PublicKey"]!["minLength"]!.GetValue<int>() == 87 && defs["p1363Signature"]!["minLength"]!.GetValue<int>() == 86, "key/signature schema drift");

        foreach ((string name, (string type, string[] bodyFields)) in requirements)
        {
            JsonObject schema = ReadObject(Path.Combine(schemaDir, name));
            Require(schema["$schema"]?.GetValue<string>() == "https://json-schema.org/draft/2020-12/schema", name + " is not Draft 2020-12");
            JsonObject specialization = schema["allOf"]!.AsArray()[1]!.AsObject();
            Require(specialization["unevaluatedProperties"]?.GetValue<bool>() == false, name + " must reject unknown envelope fields");
            JsonObject properties = specialization["properties"]!.AsObject();
            Require(properties["messageType"]!["const"]!.GetValue<string>() == type, name + " messageType drift");
            JsonObject body = properties["body"]!.AsObject();
            Require(body["additionalProperties"]?.GetValue<bool>() == false, name + " must reject unknown body fields");
            HashSet<string> required = body["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            Require(required.SetEquals(bodyFields), name + " required-field drift");
            HashSet<string> declared = body["properties"]!.AsObject().Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            Require(required.IsSubsetOf(declared), name + " requires undeclared property");
        }

        JsonObject secureBody = ReadObject(Path.Combine(schemaDir, "secure-frame.schema.json"))["allOf"]!.AsArray()[1]!["properties"]!["body"]!.AsObject();
        JsonObject counter = secureBody["properties"]!["counter"]!.AsObject();
        Require(counter["type"]!.GetValue<string>() == "string" && counter["pattern"]!.GetValue<string>() == "^[1-9][0-9]{0,19}$", "UInt64 counter schema/parser drift");
        JsonObject errorBody = ReadObject(Path.Combine(schemaDir, "error.schema.json"))["allOf"]!.AsArray()[1]!["properties"]!["body"]!.AsObject();
        HashSet<string> schemaErrorCodes = errorBody["properties"]!["code"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Require(schemaErrorCodes.SetEquals(WireParser.ErrorCodes), "error-code schema/parser drift");
    }

    private static void ValidateManifest(string baseDir)
    {
        JsonObject manifest = ReadObject(Path.Combine(baseDir, "manifest.json"));
        JsonArray files = manifest["files"]?.AsArray() ?? throw new InvalidDataException("manifest files missing");
        HashSet<string> listed = files.Select(n => n!["path"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        HashSet<string> actual = new[] { "schema", "fixtures", "vectors" }
            .SelectMany(root => Directory.EnumerateFiles(Path.Combine(baseDir, root), "*", SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(baseDir, path).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
        Require(listed.SetEquals(actual), "manifest path set differs from actual protocol asset set");
        foreach (JsonNode? node in files)
        {
            string relative = node?["path"]?.GetValue<string>() ?? throw new InvalidDataException("manifest path missing");
            string expected = node?["sha256"]?.GetValue<string>() ?? throw new InvalidDataException("manifest hash missing");
            byte[] bytes = File.ReadAllBytes(Path.Combine(baseDir, relative.Replace('/', Path.DirectorySeparatorChar)));
            Require(!bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), relative + " contains BOM");
            if (relative.EndsWith(".json") || relative.EndsWith(".md"))
            {
                Require(!bytes.Contains((byte)'\r'), relative + " is not LF-only");
                Require(bytes.Length > 0 && bytes[^1] == (byte)'\n' && (bytes.Length == 1 || bytes[^2] != (byte)'\n'), relative + " must have exactly one final LF");
            }
            Require(Hex(SHA256.HashData(bytes)) == expected, "manifest mismatch: " + relative);
            string repositoryRoot = Directory.GetParent(Directory.GetParent(baseDir)!.FullName)!.FullName;
            string repositoryRelative = "sync-security/v1/" + relative;
            string gitFilteredBlob = GitHashObject(repositoryRoot, repositoryRelative, Path.Combine(baseDir, relative.Replace('/', Path.DirectorySeparatorChar)));
            Require(gitFilteredBlob == GitBlobHash(bytes), "Git clean-filter/index bytes differ from manifest bytes: " + relative);
        }
    }

    private static void GenerateManifest(string baseDir)
    {
        string[] roots = { "schema", "fixtures", "vectors" };
        var files = roots.SelectMany(dir => Directory.EnumerateFiles(Path.Combine(baseDir, dir), "*", SearchOption.AllDirectories))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new { path = Path.GetRelativePath(baseDir, path).Replace('\\', '/'), sha256 = Hex(SHA256.HashData(File.ReadAllBytes(path))) }).ToArray();
        WriteJson(Path.Combine(baseDir, "manifest.json"), new
        {
            securityProtocolVersion = 1, status = "draft-1", generatedAtUtc = "2026-10-09T00:00:00.000Z",
            referenceValidatorVersion = "1.1.0", algorithms = new[] { "P-256-ECDSA-P1363", "P-256-ECDH-X963", "HKDF-SHA256", "AES-256-GCM" },
            limits = new { pairingLifetimeSeconds = 120, maxConcurrentPairingsGlobal = 3, maxFailedAttemptsPerPeer = 5, cooldownSeconds = 600, maxSecureFramePlaintextBytes = 1200000 }, files
        });
    }

    private static VectorInputs Inputs() => new(
        Guid.Parse("10000000-0000-4000-8000-000000000001"), Guid.Parse("20000000-0000-4000-8000-000000000002"),
        Convert.FromHexString("00112233445566778899AABBCCDDEEFF"),
        Enumerable.Range(0, 32).Select(i => (byte)i).ToArray(), Enumerable.Range(32, 32).Select(i => (byte)i).ToArray(),
        Convert.FromHexString("FFEEDDCCBBAA99887766554433221100"),
        Enumerable.Range(64, 32).Select(i => (byte)i).ToArray(), Enumerable.Range(96, 32).Select(i => (byte)i).ToArray());

    /// <summary>
    /// Key/identifier attempts a fixture can reference through setup.keyAttempts:
    /// primary (the golden vector), pairingRecovery (a fully independent pairing: new identities, device IDs, ephemeral keys,
    /// pairing ID and nonces) and sessionRecovery (a new reconnect: new session ephemeral keys, handshake ID and nonces; the
    /// identities and device IDs stay equal to primary because the peer is already pinned and must not change on reconnect).
    /// </summary>
    internal static Dictionary<string, FixtureWorld> LoadWorlds(string path)
    {
        JsonObject keys = ReadObject(path)["keys"]?.AsObject() ?? throw new InvalidDataException("keys missing");
        KeyMaterial Load(string name)
        {
            JsonObject item = keys[name]?.AsObject() ?? throw new InvalidDataException(name + " missing; run the 'init' command to add it");
            byte[] d = SecurityCrypto.FromB64(item["d"]!.GetValue<string>()), x = SecurityCrypto.FromB64(item["x"]!.GetValue<string>()), y = SecurityCrypto.FromB64(item["y"]!.GetValue<string>());
            var privateP = new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = d, Q = new ECPoint { X = x, Y = y } };
            var publicP = new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x.ToArray(), Y = y.ToArray() } };
            return new KeyMaterial(privateP, publicP);
        }

        VectorInputs primary = Inputs();
        var sessionRecoveryInputs = new VectorInputs(primary.InitiatorDeviceId, primary.ResponderDeviceId, primary.PairingId, primary.InitiatorNonce, primary.ResponderNonce,
            Convert.FromHexString("A1B2C3D4E5F60718293A4B5C6D7E8F90"),
            Enumerable.Range(160, 32).Select(i => (byte)i).ToArray(), Enumerable.Range(192, 32).Select(i => (byte)i).ToArray());
        var pairingRecoveryInputs = new VectorInputs(
            Guid.Parse("30000000-0000-4000-8000-000000000003"), Guid.Parse("40000000-0000-4000-8000-000000000004"),
            Convert.FromHexString("0F1E2D3C4B5A69788796A5B4C3D2E1F0"),
            Enumerable.Range(128, 32).Select(i => (byte)i).ToArray(), Enumerable.Range(224, 32).Select(i => (byte)(i % 256)).ToArray(),
            sessionRecoveryInputs.SessionHandshakeId, sessionRecoveryInputs.SessionInitiatorNonce, sessionRecoveryInputs.SessionResponderNonce);

        var primaryKeys = new VectorKeys(Load("initiatorIdentity"), Load("responderIdentity"), Load("initiatorEphemeral"), Load("responderEphemeral"), Load("sessionInitiatorEphemeral"), Load("sessionResponderEphemeral"));
        // Session ephemerals of pairingRecovery and pairing ephemerals of sessionRecovery are fillers that fixtures never use.
        var pairingRecoveryKeys = new VectorKeys(Load("pairingRecoveryInitiatorIdentity"), Load("pairingRecoveryResponderIdentity"), Load("pairingRecoveryInitiatorEphemeral"), Load("pairingRecoveryResponderEphemeral"),
            Load("sessionRecoveryInitiatorEphemeral"), Load("sessionRecoveryResponderEphemeral"));
        var sessionRecoveryKeys = new VectorKeys(Load("initiatorIdentity"), Load("responderIdentity"), Load("initiatorEphemeral"), Load("responderEphemeral"),
            Load("sessionRecoveryInitiatorEphemeral"), Load("sessionRecoveryResponderEphemeral"));
        return new Dictionary<string, FixtureWorld>(StringComparer.Ordinal)
        {
            ["primary"] = new(primaryKeys, primary),
            ["pairingRecovery"] = new(pairingRecoveryKeys, pairingRecoveryInputs),
            ["sessionRecovery"] = new(sessionRecoveryKeys, sessionRecoveryInputs)
        };
    }

    private static void ClearWorlds(IReadOnlyDictionary<string, FixtureWorld> worlds)
    {
        foreach (FixtureWorld world in worlds.Values)
        {
            VectorKeys k = world.Keys;
            foreach (KeyMaterial material in new[] { k.InitiatorIdentity, k.ResponderIdentity, k.InitiatorEphemeral, k.ResponderEphemeral, k.SessionInitiatorEphemeral, k.SessionResponderEphemeral })
                if (material.Private.D is { } d) CryptographicOperations.ZeroMemory(d);
        }
    }

    private static void RequireKeyHygiene(FixtureExecution execution, string label)
    {
        Require(execution.PrivateKeysReleased == execution.IssuedPrivateKeysZeroed, $"{label}: machine key references and zeroed scalar bytes disagree");
        Require(execution.PrivateKeysZeroedAfterTeardown, $"{label}: teardown left private key bytes or references behind");
        if (execution.FinalState is "failed" or "cancelled" or "expired" or "confirmed" or "idle" or "established")
            Require(execution.PrivateKeysReleased && execution.IssuedPrivateKeysZeroed, $"{label}: terminal state '{execution.FinalState}' still holds private key material");
    }

    private static void ValidateRecoveryIndependence(IReadOnlyDictionary<string, FixtureWorld> worlds)
    {
        FixtureWorld primary = worlds["primary"], pairing = worlds["pairingRecovery"], session = worlds["sessionRecovery"];
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        void Unique(string label, byte[] value) => Require(seen.TryAdd(SecurityCrypto.B64(value), label), label + " duplicates another test value");

        foreach ((string name, FixtureWorld w) in new[] { ("primary", primary), ("pairingRecovery", pairing) })
        {
            Unique(name + ".initiatorIdentity", SecurityCrypto.ExportX963(w.Keys.InitiatorIdentity.Public));
            Unique(name + ".responderIdentity", SecurityCrypto.ExportX963(w.Keys.ResponderIdentity.Public));
            Unique(name + ".initiatorPairingEphemeral", SecurityCrypto.ExportX963(w.Keys.InitiatorEphemeral.Public));
            Unique(name + ".responderPairingEphemeral", SecurityCrypto.ExportX963(w.Keys.ResponderEphemeral.Public));
            Unique(name + ".initiatorDeviceId", SecurityCrypto.GuidBytes(w.Inputs.InitiatorDeviceId));
            Unique(name + ".responderDeviceId", SecurityCrypto.GuidBytes(w.Inputs.ResponderDeviceId));
            Unique(name + ".pairingId", w.Inputs.PairingId);
            Unique(name + ".pairingInitiatorNonce", w.Inputs.InitiatorNonce);
            Unique(name + ".pairingResponderNonce", w.Inputs.ResponderNonce);
        }
        foreach ((string name, FixtureWorld w) in new[] { ("primary", primary), ("sessionRecovery", session) })
        {
            Unique(name + ".initiatorSessionEphemeral", SecurityCrypto.ExportX963(w.Keys.SessionInitiatorEphemeral.Public));
            Unique(name + ".responderSessionEphemeral", SecurityCrypto.ExportX963(w.Keys.SessionResponderEphemeral.Public));
            Unique(name + ".sessionHandshakeId", w.Inputs.SessionHandshakeId);
            Unique(name + ".sessionInitiatorNonce", w.Inputs.SessionInitiatorNonce);
            Unique(name + ".sessionResponderNonce", w.Inputs.SessionResponderNonce);
        }
        // A reconnect re-uses the pinned peer: identities and device IDs must be unchanged for sessionRecovery.
        Require(SecurityCrypto.ExportX963(session.Keys.InitiatorIdentity.Public).SequenceEqual(SecurityCrypto.ExportX963(primary.Keys.InitiatorIdentity.Public))
            && SecurityCrypto.ExportX963(session.Keys.ResponderIdentity.Public).SequenceEqual(SecurityCrypto.ExportX963(primary.Keys.ResponderIdentity.Public))
            && session.Inputs.InitiatorDeviceId == primary.Inputs.InitiatorDeviceId && session.Inputs.ResponderDeviceId == primary.Inputs.ResponderDeviceId,
            "sessionRecovery must keep the pinned identities and device IDs");

        foreach ((string name, FixtureWorld w) in new[] { ("primary", primary), ("pairingRecovery", pairing) })
        {
            byte[] transcript = SecurityCrypto.PairingTranscript(w.Keys, w.Inputs); byte[] hash = SHA256.HashData(transcript);
            byte[] secret = SecurityCrypto.SharedSecret(w.Keys.InitiatorEphemeral.Private, SecurityCrypto.ExportX963(w.Keys.ResponderEphemeral.Public));
            DerivedPairing derived = SecurityCrypto.DerivePairing(secret, hash);
            Unique(name + ".pairingTranscript", transcript);
            Unique(name + ".pairingSecret", secret);
            Unique(name + ".initiatorConfirmationKey", derived.InitiatorConfirmationKey);
            Unique(name + ".responderConfirmationKey", derived.ResponderConfirmationKey);
            CryptographicOperations.ZeroMemory(secret);
            CryptographicOperations.ZeroMemory(derived.InitiatorConfirmationKey); CryptographicOperations.ZeroMemory(derived.ResponderConfirmationKey);
        }
        foreach ((string name, FixtureWorld w) in new[] { ("primary", primary), ("sessionRecovery", session) })
        {
            byte[] transcript = SecurityCrypto.SessionTranscript(w.Keys, w.Inputs);
            byte[] secret = SecurityCrypto.SharedSecret(w.Keys.SessionInitiatorEphemeral.Private, SecurityCrypto.ExportX963(w.Keys.SessionResponderEphemeral.Public));
            DerivedSession derived = SecurityCrypto.DeriveSession(secret, SHA256.HashData(transcript));
            Unique(name + ".sessionTranscript", transcript);
            Unique(name + ".sessionSecret", secret);
            Unique(name + ".sessionId", derived.SessionId);
            Unique(name + ".initiatorToResponderKey", derived.InitiatorToResponderKey);
            Unique(name + ".responderToInitiatorKey", derived.ResponderToInitiatorKey);
            Unique(name + ".initiatorToResponderNoncePrefix", derived.InitiatorToResponderNoncePrefix);
            Unique(name + ".responderToInitiatorNoncePrefix", derived.ResponderToInitiatorNoncePrefix);
            CryptographicOperations.ZeroMemory(secret);
            CryptographicOperations.ZeroMemory(derived.InitiatorToResponderKey); CryptographicOperations.ZeroMemory(derived.ResponderToInitiatorKey);
            CryptographicOperations.ZeroMemory(derived.InitiatorToResponderNoncePrefix); CryptographicOperations.ZeroMemory(derived.ResponderToInitiatorNoncePrefix);
        }
    }

    private static void ValidateRecoveryFixtureMessages(string baseDir)
    {
        JsonObject vector = ReadObject(Path.Combine(baseDir, "vectors", "pairing-session-vector.json"));
        List<JsonObject> OfType(JsonObject fixture, string type) => (fixture["operations"]?.AsArray() ?? []).Select(o => o?["message"] as JsonObject)
            .Where(m => m is not null && m["messageType"]?.GetValue<string>() == type).Select(m => m!).ToList();
        void Differ(List<JsonObject> messages, params string[] fields)
        {
            Require(messages.Count == 2, "recovery fixture must contain exactly two attempts of the same message type");
            Require(messages[0]["messageId"]!.GetValue<string>() != messages[1]["messageId"]!.GetValue<string>(), "recovery attempt reuses a message ID");
            foreach (string field in fields)
                Require(messages[0]["body"]![field]!.ToJsonString() != messages[1]["body"]![field]!.ToJsonString(), $"recovery attempt reuses body.{field}");
        }
        void TwoDistinctAttempts(JsonObject fixture, string expected)
        {
            string[] attempts = (fixture["setup"]?["keyAttempts"]?.AsArray() ?? []).Select(n => n!.GetValue<string>()).ToArray();
            Require(attempts.Length == 2 && attempts[0] == "primary" && attempts[1] == expected, $"recovery fixture must declare keyAttempts [primary, {expected}]");
        }

        JsonObject pairing = ReadObject(Path.Combine(baseDir, "fixtures", "valid", "pairing-failure-new-attempt.json"));
        TwoDistinctAttempts(pairing, "pairingRecovery");
        Differ(OfType(pairing, "pairingOffer"), "pairingId", "initiatorDeviceId", "initiatorIdentityPublicKey", "initiatorEphemeralPublicKey", "initiatorNonce");
        Differ(OfType(pairing, "pairingResponse"), "pairingId", "initiatorDeviceId", "responderDeviceId", "initiatorIdentityPublicKey", "responderIdentityPublicKey",
            "initiatorEphemeralPublicKey", "responderEphemeralPublicKey", "initiatorNonce", "responderNonce", "responderSignature");

        JsonObject session = ReadObject(Path.Combine(baseDir, "fixtures", "valid", "session-failure-new-reconnect.json"));
        TwoDistinctAttempts(session, "sessionRecovery");
        List<JsonObject> offers = OfType(session, "sessionOffer");
        Differ(offers, "sessionHandshakeId", "initiatorEphemeralPublicKey", "initiatorNonce", "initiatorSignature");
        Require(offers[0]["body"]!["initiatorIdentityPublicKey"]!.ToJsonString() == offers[1]["body"]!["initiatorIdentityPublicKey"]!.ToJsonString(), "reconnect must present the pinned identity");
        Differ(OfType(session, "sessionResponse"), "sessionHandshakeId", "initiatorEphemeralPublicKey", "responderEphemeralPublicKey", "initiatorNonce", "responderNonce", "responderSignature");
        List<JsonObject> frames = OfType(session, "secureFrame");
        Require(frames.Count == 1, "reconnect fixture must prove the new direction keys with one secure frame");
        JsonObject primaryFrame = vector["frame"]!.AsObject();
        Require(frames[0]["body"]!["sessionId"]!.GetValue<string>() != vector["session"]!["sessionId"]!.GetValue<string>(), "recovered session reuses the primary session ID");
        Require(frames[0]["body"]!["ciphertext"]!.GetValue<string>() != primaryFrame["ciphertext"]!.GetValue<string>(), "recovered frame reuses the primary ciphertext");
        Require(frames[0]["body"]!["tag"]!.GetValue<string>() != primaryFrame["tag"]!.GetValue<string>(), "recovered frame reuses the primary tag");
    }

    private static void ValidateLocalKeyOwnership(IReadOnlyDictionary<string, FixtureWorld> worlds)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        foreach (Type type in new[] { typeof(SecurityReferenceMachine), typeof(EndpointContext), typeof(TrustedPeer) })
            foreach (FieldInfo field in type.GetFields(all))
                Require(field.FieldType != typeof(VectorKeys) && field.FieldType != typeof(KeyMaterial) && field.FieldType != typeof(ECParameters) && field.FieldType != typeof(VectorInputs),
                    $"{type.Name}.{field.Name} must not hold two-sided test key material");

        VectorKeys keys = worlds["primary"].Keys;
        foreach (string role in new[] { "initiator", "responder" })
        {
            bool initiator = role == "initiator";
            using var provider = new LocalKeyProvider(role, [keys, worlds["pairingRecovery"].Keys]);
            OwnedPrivateKey pairingKey = provider.IssuePairingEphemeral(), sessionKey = provider.IssueSessionEphemeral();
            KeyMaterial ownPairing = initiator ? keys.InitiatorEphemeral : keys.ResponderEphemeral, remotePairing = initiator ? keys.ResponderEphemeral : keys.InitiatorEphemeral;
            KeyMaterial ownSession = initiator ? keys.SessionInitiatorEphemeral : keys.SessionResponderEphemeral;
            Require(pairingKey.Parameters.Q.X!.SequenceEqual(ownPairing.Public.Q.X!) && !pairingKey.Parameters.Q.X!.SequenceEqual(remotePairing.Public.Q.X!), role + " provider issued a non-local pairing key");
            Require(sessionKey.Parameters.Q.X!.SequenceEqual(ownSession.Public.Q.X!), role + " provider issued a non-local session key");
            Require(provider.LocalIdentityPublicKey.SequenceEqual(SecurityCrypto.ExportX963((initiator ? keys.InitiatorIdentity : keys.ResponderIdentity).Public)), role + " identity public key mismatch");
            Require(!provider.AllIssuedZeroed, "issued keys must be live before release");
            pairingKey.Zero();
            Require(pairingKey.IsZeroed && !provider.AllIssuedZeroed, "zeroing one key must not hide the other live key");
            sessionKey.Zero();
            Require(provider.AllIssuedZeroed, "all issued keys should read as zero after Zero()");
            try { _ = pairingKey.Parameters; throw new InvalidOperationException("zeroed key remained usable"); }
            catch (ContractException error) when (error.Code == "invalid_key_material") { }
        }
    }

    private static void ValidateReplayWindow()
    {
        var window = new ReplayWindow();
        Require(window.Accept(1), "first counter rejected"); Require(window.Accept(2), "next counter rejected");
        Require(!window.Accept(2), "duplicate accepted"); Require(!window.Accept(1), "backward accepted");
        Require(window.Accept(3), "forward counter rejected");
    }

    private static void VerifyGoldenSignature(JsonObject root, string section, string property, KeyMaterial key, byte[] transcript)
    {
        byte[] signature = SecurityCrypto.FromB64(root[section]![property]!.GetValue<string>());
        Require(signature.Length == 64, "signature not P1363");
        Require(SecurityCrypto.Verify(SecurityCrypto.ExportX963(key.Public), transcript, signature), "signature verify failed");
    }
    private static byte[] StableSignature(string vectorPath, string section, string property, KeyMaterial key, byte[] transcript)
    {
        if (File.Exists(vectorPath))
        {
            try
            {
                JsonObject vector = ReadObject(vectorPath);
                byte[] existing = SecurityCrypto.FromB64(vector[section]![property]!.GetValue<string>());
                if (SecurityCrypto.Verify(SecurityCrypto.ExportX963(key.Public), transcript, existing)) return existing;
            }
            catch { }
        }
        return SecurityCrypto.Sign(key.Private, transcript);
    }
    private static void Clear(DerivedPairing pd, DerivedSession sd, VectorKeys keys)
    {
        foreach (byte[] value in new[] { pd.InitiatorConfirmationKey, pd.ResponderConfirmationKey, sd.InitiatorToResponderKey, sd.ResponderToInitiatorKey, sd.InitiatorToResponderNoncePrefix, sd.ResponderToInitiatorNoncePrefix })
            CryptographicOperations.ZeroMemory(value);
        foreach (KeyMaterial material in new[] { keys.InitiatorIdentity, keys.ResponderIdentity, keys.InitiatorEphemeral, keys.ResponderEphemeral, keys.SessionInitiatorEphemeral, keys.SessionResponderEphemeral })
            if (material.Private.D is { } d) CryptographicOperations.ZeroMemory(d);
    }
    private static void EqualB64(JsonObject root, string section, string property, byte[] actual) => Require(root[section]![property]!.GetValue<string>() == SecurityCrypto.B64(actual), section + "." + property + " mismatch");
    private static void EqualString(JsonObject root, string section, string property, string actual) => Require(root[section]![property]!.GetValue<string>() == actual, section + "." + property + " mismatch");
    private static void ExpectAuthFailure(byte[] key, CipherResult cipher)
    {
        try { _ = SecurityCrypto.Decrypt(key, cipher); throw new InvalidOperationException("tamper accepted"); }
        catch (AuthenticationTagMismatchException) { }
    }
    private static void ExpectCrypto(string message, Action action) { try { action(); throw new InvalidOperationException("expected rejection"); } catch (CryptographicException ex) when (ex.Message == message) { } }
    private static byte[] Flip(byte[] value) { byte[] copy = value.ToArray(); copy[^1] ^= 1; return copy; }
    private static JsonObject ReadObject(string path) => JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw new InvalidDataException(path + " is not an object");
    private static string Hex(ReadOnlySpan<byte> value) => Convert.ToHexString(value).ToLowerInvariant();
    private static string GitHashObject(string root, string relative, string file)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            ArgumentList = { "hash-object", "--path=" + relative, file }
        };
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start git hash-object.");
        string output = process.StandardOutput.ReadToEnd().Trim(); string error = process.StandardError.ReadToEnd(); process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("git hash-object failed: " + error.Trim());
        return output;
    }
    private static string GitBlobHash(byte[] bytes)
    {
        byte[] header = Encoding.ASCII.GetBytes("blob " + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\0");
        byte[] input = new byte[header.Length + bytes.Length]; header.CopyTo(input, 0); bytes.CopyTo(input, header.Length);
        return Convert.ToHexString(SHA1.HashData(input)).ToLowerInvariant();
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    private static void WriteJson(string path, object value) => WriteText(path, JsonSerializer.Serialize(value, JsonOptions) + "\n");
    private static void WriteText(string path, string value) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, value.Replace("\r\n", "\n"), new UTF8Encoding(false)); }
}

internal sealed class ReplayWindow
{
    private ulong _highest;
    internal bool Accept(ulong counter)
    {
        if (counter == 0 || counter == ulong.MaxValue || counter <= _highest) return false;
        _highest = counter; return true;
    }
}
