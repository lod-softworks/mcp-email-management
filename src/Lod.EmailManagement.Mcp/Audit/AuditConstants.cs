namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Constants for audit log outcomes and UI audit action names.
/// </summary>
public static class AuditConstants
{
    public static class Outcomes
    {
        public const string Allowed = "Allowed";
        public const string Denied = "Denied";
        public const string DeniedTool = "DeniedTool";
        public const string DeniedMailbox = "DeniedMailbox";
        public const string Redirect = "Redirect";
        public const string Error = "Error";
    }

    public static class UiActions
    {
        public const string PageView = "PageView";
        public const string LoginInitiated = "LoginInitiated";
        public const string LoginDenied = "LoginDenied";
        public const string Logout = "Logout";
        public const string ConsentApproved = "ConsentApproved";
        public const string ConsentDenied = "ConsentDenied";
        public const string ClientPermissionsUpdated = "ClientPermissionsUpdated";
        public const string ClientDeleted = "ClientDeleted";
    }
}
