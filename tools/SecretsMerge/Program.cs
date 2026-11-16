using SecretsMerge;

// Usage: dotnet run --project tools/SecretsMerge -- plan | write [--replace] | check
// Connection string from SECRETS_MERGE_MONGO, root database name from SECRETS_MERGE_ROOT_DB (see Cli).
return await Cli.RunAsync(args, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
