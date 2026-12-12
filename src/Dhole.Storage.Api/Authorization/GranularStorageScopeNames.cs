namespace Dhole.Storage.Api.Authorization;

internal static class GranularStorageScopeNames
{
    public const string VersionsCreate = "dhole.storage.versions.create";
    public const string FilesView = "dhole.storage.files.view";
    public const string FilesViewSummary = "dhole.storage.files.view-summary";
    public const string FilesViewDetail = "dhole.storage.files.view-detail";
    public const string FilesViewByEntity = "dhole.storage.files.view-by-entity";
    public const string VersionsSetCurrent = "dhole.storage.versions.set-current";
    public const string FilesDelete = "dhole.storage.files.delete";
    public const string ProvidersView = "dhole.storage.providers.view";
    public const string ProvidersViewDetail = "dhole.storage.providers.view-detail";
    public const string ProvidersCreate = "dhole.storage.providers.create";
    public const string ProvidersEdit = "dhole.storage.providers.edit";
    public const string ProvidersSetActive = "dhole.storage.providers.set-active";
}
