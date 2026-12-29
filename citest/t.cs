using System.Reflection; using System.Text.Json;
var t = Assembly.LoadFrom(Path.GetFullPath(args[0])).GetType("TorviaSearch.Services.TmdbClient")!;
var m = t.GetMethod("ReadImages", BindingFlags.NonPublic | BindingFlags.Static)!;
string First(string json, bool textless) { using var d = JsonDocument.Parse("{\"x\":[" + json + "]}"); return ((List<string>)m.Invoke(null, new object[] { d.RootElement, "x", new List<string> { "en", "ml" }, textless })!)[0].Split('/')[^1]; }
string I(string n, string? l, double a, int c, int w = 1000) => $"{{\"file_path\":\"/{n}.png\",\"iso_639_1\":{(l == null ? "null" : "\"" + l + "\"")},\"vote_average\":{a.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"vote_count\":{c},\"width\":{w}}}";
var bad = 0; void Ok(string n, string got, string want) { Console.WriteLine((got == want ? "PASS " : "FAIL ") + n + " " + got); if (got != want) bad++; }
Ok("20 votes of 6 beat one 10", First(I("one", "en", 10, 1) + "," + I("many", "en", 6, 20), false), "many.png");
Ok("many high beat many low", First(I("low", "en", 5.2, 30) + "," + I("high", "en", 7, 12), false), "high.png");
Ok("voted beats no votes", First(I("none", "en", 0, 0, 3000) + "," + I("liked", "en", 5.4, 4), false), "liked.png");
Ok("disliked loses to no votes", First(I("dis", "en", 2, 6) + "," + I("none", "en", 0, 0), false), "none.png");
Ok("language first", First(I("ml", "ml", 9, 50) + "," + I("en", "en", 5, 1), false), "en.png");
Ok("backdrop: textless first", First(I("en", "en", 9, 50) + "," + I("clean", null, 5, 1), true), "clean.png");
Ok("no votes: widest", First(I("s", "en", 0, 0, 500) + "," + I("w", "en", 0, 0, 2000), false), "w.png");
return bad;
