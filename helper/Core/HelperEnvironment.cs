namespace DshSelectionHelper.Core;

internal sealed record HelperEnvironment(string Token)
{
    public const string TokenVariable = "DSH_SELECTION_TRANSLATE_TOKEN";

    public static bool TryRead(out HelperEnvironment? environment)
    {
        environment = null;
        var token = Environment.GetEnvironmentVariable(TokenVariable);
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        environment = new HelperEnvironment(token);
        return true;
    }
}
