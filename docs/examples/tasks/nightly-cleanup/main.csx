var days = Convert.ToInt32(ctx.Parameters["retentionDays"]);
ctx.Log.Info($"Removing sessions older than {days} days");
return new { removed = 0 };
