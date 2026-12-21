// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Bibles;

return await BiblesCli.RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);
