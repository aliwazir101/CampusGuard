namespace CampusGuard.Web.Components.Pages;

/// <summary>
/// UI-PLAN P0: the words of the two small pages every user can meet, "Page not
/// found" (NotFound.razor) and "Something went wrong" (Error.razor). Both lead
/// back to Live, as the "no access" view does.
/// </summary>
public static class SmallPagesView
{
    public const string NotFoundTitle = "Page not found";
    public const string NotFoundLine = "There is no page at this address. The link may be old or mistyped.";

    public const string ErrorTitle = "Something went wrong";
    public const string ErrorLine = "This page could not be shown. Go to Live and try again. If it keeps happening, tell the administrator.";

    /// <summary>Small print before the request number, which helps the administrator find the failure in the log.</summary>
    public const string RequestLabel = "Request number for the administrator:";

    public const string GoToLive = NoAccessView.GoToLive;
}
