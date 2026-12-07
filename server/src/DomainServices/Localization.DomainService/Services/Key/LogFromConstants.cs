namespace Localization.DomainService.Services
{
    public static class LogFromConstants
    {
        public const string KeyCreate = "KeyController.Create";
        public const string KeySave = "KeyController.Save";
        public const string KeyBulkCreate = "KeyController.BulkCreate";
        public const string KeyBulkSave = "KeyController.BulkSave";
        public const string KeyDelete = "KeyController.Delete";
        public const string KeyBulkDelete = "KeyController.BulkDelete";
        public const string KeyBulkMove = "KeyController.BulkMove";
        public const string TranslateAll = "TranslateAll";
        public const string TranslateKey = "TranslateKey";
        public const string BulkTranslateKey = "BulkTranslateKey";
        public const string UilmImportUpdate = "UilmImport.Update";
        public const string UilmImportInsert = "UilmImport.Insert";
        /// <summary>The one row an import leaves when it succeeded and wrote no key (no key data, the import's operation id).</summary>
        public const string UilmImportNoChange = "UilmImport.NoChange";
        public const string Rollback = "Rollback";
        public const string Published = "Published";
        public const string PublishFailed = "PublishFailed";
        public const string EnvironmentDataMigration = "EnvironmentDataMigration";
    }
}
