using CompatReplay;

// Usage: see Cli. Credentials come from the environment variables named by --tenant-key-env and --bearer-env.
return await Cli.RunAsync(args, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
