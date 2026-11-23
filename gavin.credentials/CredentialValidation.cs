namespace Gavin.Credentials;

public static class CredentialValidation
{
    public static IReadOnlyList<FieldProblem> Users(IReadOnlyList<UserEdit> users)
    {
        var problems = new List<FieldProblem>();

        for (var i = 0; i < users.Count; i++)
        {
            var prefix = $"users[{i}]";
            var user = users[i];

            if (string.IsNullOrWhiteSpace(user.Name))
                problems.Add(new FieldProblem($"{prefix}.name", "A user needs a name, which is what you type after user=."));
            else if (!IsValidName(user.Name.Trim()))
                problems.Add(new FieldProblem($"{prefix}.name", $"'{user.Name}' can only use letters, digits, '-', '_' and '.'."));

            if (string.IsNullOrWhiteSpace(user.Email))
                problems.Add(new FieldProblem($"{prefix}.email", "A user needs the email address they sign in with."));
            else if (!user.Email.Contains('@'))
                problems.Add(new FieldProblem($"{prefix}.email", $"'{user.Email}' is not an email address."));

            if (user.Password.IsMissing)
                problems.Add(new FieldProblem($"{prefix}.password", "A new user needs a password."));

            if (user.Service == CredentialService.Rest)
            {
                if (string.IsNullOrWhiteSpace(user.AccountGuid))
                    problems.Add(new FieldProblem($"{prefix}.accountGuid", "A REST user needs the account GUID, which is sent as client_id."));
                else if (!Guid.TryParse(user.AccountGuid.Trim(), out _))
                    problems.Add(new FieldProblem($"{prefix}.accountGuid", $"'{user.AccountGuid}' is not a GUID."));

                if (!string.IsNullOrWhiteSpace(user.InternalUserAccountGuid) && !Guid.TryParse(user.InternalUserAccountGuid.Trim(), out _))
                    problems.Add(new FieldProblem($"{prefix}.internalUserAccountGuid", $"'{user.InternalUserAccountGuid}' is not a GUID."));
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < users.Count; i++)
        {
            var name = users[i].Name.Trim();

            if (name.Length > 0 && !seen.Add($"{users[i].Service.Key()}:{name}"))
                problems.Add(new FieldProblem($"users[{i}].name", $"'{name}' is used by more than one {users[i].Service.DisplayName()} user."));
        }

        return problems;
    }

    public static bool IsValidName(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
