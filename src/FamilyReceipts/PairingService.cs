#if ANDROID
using Plugin.Firebase.Firestore;

namespace FamilyReceipts;

/// <summary>
/// Creates and consumes one-time pairing invitations using Firestore transactions.
/// Access to these documents is constrained by the root firestore.rules file.
/// </summary>
internal static class PairingService
{
    private const string UsersCollection = "users";
    private const string InvitesCollection = "pairingInvites";
    private const string FamiliesCollection = "families";
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int InviteCodeLength = 10;

    public static async Task<string?> GetFamilyAsync(string uid)
    {
        var firestore = CrossFirebaseFirestore.Current;
        var userReference = firestore.GetDocument($"{UsersCollection}/{uid}");
        Plugin.Firebase.Firestore.IDocumentSnapshot<PairingUserDocument> snapshot;
        try
        {
            snapshot = await userReference.GetDocumentSnapshotAsync<PairingUserDocument>(Source.Server);
        }
        catch (Exception exception)
        {
            throw new PairingOperationException("чтении профиля пользователя", exception);
        }

        if (snapshot.Data is null)
            return null;

        var familyId = snapshot.Data.FamilyId;
        if (string.IsNullOrWhiteSpace(familyId))
            return null;

        Plugin.Firebase.Firestore.IDocumentSnapshot<PairingFamilyDocument> familySnapshot;
        try
        {
            familySnapshot = await firestore
                .GetDocument($"{FamiliesCollection}/{familyId}")
                .GetDocumentSnapshotAsync<PairingFamilyDocument>(Source.Server);
        }
        catch (Exception exception)
        {
            throw new PairingOperationException("чтении данных семьи", exception);
        }

        return familySnapshot.Data is not null ? familyId : null;
    }

    public static async Task<string> CreateInviteAsync(string uid)
    {
        var firestore = CrossFirebaseFirestore.Current;
        var userReference = firestore.GetDocument($"{UsersCollection}/{uid}");

        // Use Dictionary<object, object> for writes: the string-keyed dictionary binds
        // to the POCO overload, which serializes it as an empty document.
        // Create the profile separately. This keeps invite creation independent from
        // Firestore's getAfter/existsAfter evaluation for documents in the same batch.
        try
        {
            await firestore.RunTransactionAsync<bool>(transaction =>
            {
                var profile = transaction.GetDocument<PairingUserDocument>(userReference);
                if (profile.Data is not null)
                {
                    if (!string.IsNullOrWhiteSpace(profile.Data.FamilyId))
                        throw new InvalidOperationException("Этот аккаунт уже подключён к семье.");
                    return true;
                }

                transaction.SetData(userReference, new Dictionary<object, object>
                {
                    ["createdAt"] = FieldValue.ServerTimestamp()
                }, SetOptions.Merge());
                return true;
            });
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new PairingOperationException("создании профиля пользователя", exception);
        }

        var code = CreateCode();
        var inviteReference = firestore.GetDocument($"{InvitesCollection}/{code}");
        try
        {
            // The code has enough random entropy that checking for collisions first
            // is unnecessary. A direct create also avoids a rules-protected read of
            // a document that is expected not to exist.
            await inviteReference.SetDataAsync(new Dictionary<object, object>
            {
                ["creatorUid"] = uid,
                ["createdAt"] = FieldValue.ServerTimestamp(),
                ["expiresAt"] = DateTimeOffset.UtcNow.AddMinutes(30)
            }, SetOptions.Merge());
        }
        catch (Exception exception)
        {
            throw new PairingOperationException("создании кода приглашения", exception);
        }

        return code;
    }

    public static async Task JoinFamilyAsync(string uid, string code)
    {
        if (code.Length != InviteCodeLength || code.Any(character => !CodeAlphabet.Contains(character)))
            throw new InvalidOperationException("Неверный код приглашения. Проверьте его и попробуйте ещё раз.");

        var firestore = CrossFirebaseFirestore.Current;
        var inviteReference = firestore.GetDocument($"{InvitesCollection}/{code}");
        var joiningUserReference = firestore.GetDocument($"{UsersCollection}/{uid}");
        var familyId = Guid.NewGuid().ToString("N");
        var familyReference = firestore.GetDocument($"{FamiliesCollection}/{familyId}");

        await firestore.RunTransactionAsync<bool>(transaction =>
        {
            // Firestore transactions require all reads to happen before the first write.
            var invite = transaction.GetDocument<PairingInviteDocument>(inviteReference);
            var joiningUser = transaction.GetDocument<PairingUserDocument>(joiningUserReference);

            if (invite.Data is null)
                throw new InvalidOperationException("Код приглашения не найден или срок его действия истёк.");
            if (joiningUser.Data is not null && !string.IsNullOrWhiteSpace(joiningUser.Data.FamilyId))
                throw new InvalidOperationException("Этот аккаунт уже подключён к семье.");

            var inviteData = invite.Data;
            var creatorUid = inviteData.CreatorUid;
            if (string.IsNullOrWhiteSpace(creatorUid) || creatorUid == uid)
                throw new InvalidOperationException("Используйте код, созданный другим аккаунтом.");
            if (!string.IsNullOrWhiteSpace(inviteData.ConsumedBy))
                throw new InvalidOperationException("Этот код приглашения уже использован.");

            transaction.SetData(familyReference, new Dictionary<object, object>
            {
                ["createdBy"] = creatorUid,
                ["members"] = new[] { creatorUid, uid },
                ["inviteCode"] = code,
                ["createdAt"] = FieldValue.ServerTimestamp()
            }, SetOptions.Merge());

            transaction.UpdateData(inviteReference,
                ("consumedBy", uid),
                ("familyId", familyId));
            if (joiningUser.Data is null)
            {
                transaction.SetData(joiningUserReference, new Dictionary<object, object>
                {
                    ["createdAt"] = FieldValue.ServerTimestamp(),
                    ["familyId"] = familyId
                }, SetOptions.Merge());
            }
            else
            {
                transaction.UpdateData(joiningUserReference, ("familyId", familyId));
            }
            transaction.UpdateData(firestore.GetDocument($"{UsersCollection}/{creatorUid}"),
                ("familyId", familyId));
            return true;
        });
    }

    private static string CreateCode()
    {
        Span<byte> randomBytes = stackalloc byte[InviteCodeLength];
        System.Security.Cryptography.RandomNumberGenerator.Fill(randomBytes);

        Span<char> characters = stackalloc char[InviteCodeLength];
        for (var index = 0; index < characters.Length; index++)
            characters[index] = CodeAlphabet[randomBytes[index] % CodeAlphabet.Length];

        return new string(characters);
    }

}

// Plugin.Firebase maps snapshot data through annotated properties, not dictionary entries.
internal sealed class PairingUserDocument : IFirestoreObject
{
    [FirestoreProperty("familyId")]
    public string? FamilyId { get; set; }
}

internal sealed class PairingInviteDocument : IFirestoreObject
{
    [FirestoreProperty("creatorUid")]
    public string? CreatorUid { get; set; }

    [FirestoreProperty("consumedBy")]
    public string? ConsumedBy { get; set; }
}

internal sealed class PairingFamilyDocument : IFirestoreObject
{
    [FirestoreProperty("createdBy")]
    public string? CreatedBy { get; set; }
}
internal sealed class PairingOperationException(string operation, Exception innerException)
    : Exception($"Ошибка при {operation}.", innerException)
{
    public string Operation { get; } = operation;
}
#endif
