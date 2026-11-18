using Blocks.Lmt.Repositories.ArchiveAndDelete;
using Blocks.DataAccess;
using Blocks.DataAccess;
using Blocks.Lmt.Repositories.ColdRestore;
using Blocks.Lmt.Repositories.LogTraceBackup;
using Blocks.Lmt.Repositories.Logs;
using Blocks.Lmt.Repositories.Shared;
using Blocks.Lmt.Repositories.Trace;
using Blocks.Lmt.Services.ArchiveAndDelete;
using Blocks.Lmt.Services.BlocksServices;
using Blocks.Lmt.Services.ColdRestore;
using Blocks.Lmt.Services.Logs;
using Blocks.Lmt.Services.Trace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Blocks.Lmt.Utilities
{
    public static class CloudLmtServiceCollectionExtensions
    {
        public static void AddCloudLmtServices(this IServiceCollection services)
        {
            services.AddBlocksDataAccessOnce();
            services.AddSingleton<ILogService, LogService>();
            services.AddSingleton<ILogRepository, LogRepository>();
            services.AddSingleton<ITraceRepository, TraceRepository>();
            services.AddSingleton<ITraceService, TraceService>();
            services.AddSingleton<IBlocksServicesService, BlocksServicesService>();

            services.AddSingleton<ILmtArchiveRestoreConfigurationRepository, LmtArchiveRestoreConfigurationsRepository>();
            services.AddSingleton<IBlobStorage, BlobStorage>();
            services.AddSingleton<IArchiveRepository, ArchiveRepository>();
            services.AddSingleton<ILogTraceBackupRepository, LogTraceBackupRepository>();
            // The backup reads "today" and its time budget from the clock; tests substitute it.
            services.TryAddSingleton(TimeProvider.System);
            services.AddSingleton<IArchiveService, ArchiveService>();
            services.AddSingleton<ILogTraceRestoreRepository, LogTraceRestoreRepository>();
            services.AddSingleton<ILogTraceRestoreResultRepository, LogTraceRestoreResultRepository>();
            services.AddSingleton<ILogTraceRestoreParquetReader, LogTraceRestoreParquetReader>();
            services.AddSingleton<ILogTraceRestoreService, LogTraceRestoreService>();
            services.AddSingleton<IArchiveRestoreRepository, ArchiveRestoreRepository>();
            services.AddSingleton<IArchiveRestoreService, ArchiveRestoreService>();
            services.AddSingleton<IRestoreIndexInitializer, RestoreIndexInitializer>();
            services.AddSingleton<IRestoreUserRepository, RestoreUserRepository>();
        }
    }
}
