using NewDay.Server;

// Everything is in ServerApp.RunAsync, so a hoster's own program can do the same with additional modules
// (docs/specs/e-invoice-channel-seams.md, decision 36). The modules this distribution ships are in Distribution.
await ServerApp.RunAsync(args).ConfigureAwait(false);
