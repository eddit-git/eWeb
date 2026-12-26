namespace eWeb.Core;

public enum FieldKind
{
    None, UserName, Password, NewPassword,
    FullName, FirstName, LastName, Company, Email, Phone, Street, Street2, City, Region, PostalCode, Country,
    CardHolder, CardNumber, CardExpiry, CardMonth, CardYear,
}

/// <summary>A field the user turned to. Everything here comes from the page and is only a description of it.</summary>
/// <param name="Origin">Reported by Chromium for the frame, and checked again when filling.</param>
/// <param name="Form">Every kind of field in the same form.</param>
/// <param name="Document">Identifies the document inside the engine.</param>
public sealed record FormField(string Origin, FieldKind Kind, IReadOnlyList<FieldKind> Form, double X, double Y, double Width, double Height, int Document)
{
    public bool IsSignUp => Form.Contains(FieldKind.NewPassword);
    public bool IsLogin => Kind is FieldKind.UserName or FieldKind.Password or FieldKind.NewPassword;
    public bool IsCard => Kind >= FieldKind.CardHolder;
}

/// <summary>What the user typed into a form they sent.</summary>
public sealed record SubmittedLogin(string Origin, string UserName, string Password)
{
    public override string ToString() => "SubmittedLogin";
}

public static class FormValues
{
    public static IReadOnlyDictionary<FieldKind, string> Of(Credential credential) => new Dictionary<FieldKind, string>
    {
        [FieldKind.UserName] = credential.UserName, [FieldKind.Email] = credential.UserName, [FieldKind.Password] = credential.Password,
    };

    public static IReadOnlyDictionary<FieldKind, string> Of(Identity identity) => new Dictionary<FieldKind, string>
    {
        [FieldKind.FullName] = $"{identity.FirstName} {identity.LastName}".Trim(), [FieldKind.FirstName] = identity.FirstName, [FieldKind.LastName] = identity.LastName,
        [FieldKind.Company] = identity.Company, [FieldKind.Email] = identity.Email, [FieldKind.Phone] = identity.Phone,
        [FieldKind.Street] = identity.Street, [FieldKind.Street2] = identity.Street2, [FieldKind.City] = identity.City,
        [FieldKind.Region] = identity.Region, [FieldKind.PostalCode] = identity.PostalCode, [FieldKind.Country] = identity.Country,
    };

    public static IReadOnlyDictionary<FieldKind, string> Of(PaymentCard card) => new Dictionary<FieldKind, string>
    {
        [FieldKind.CardHolder] = card.Holder, [FieldKind.CardNumber] = card.Number, [FieldKind.CardExpiry] = $"{card.Month:00}/{card.Year % 100:00}",
        [FieldKind.CardMonth] = $"{card.Month:00}", [FieldKind.CardYear] = card.Year.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}
