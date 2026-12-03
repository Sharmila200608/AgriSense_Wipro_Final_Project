namespace AgriSense.Web.Services;
public static class CropArt {
  public static string Emoji(string name) => (name ?? "").ToLowerInvariant() switch {
    "rice" or "wheat" or "paddy" => "\U0001F33E", "banana" => "\U0001F34C", "maize" or "corn" => "\U0001F33D", "cotton" => "\u2601\uFE0F",
    "tomato" => "\U0001F345", "onion" => "\U0001F9C5", "chilli" or "chili" => "\U0001F336\uFE0F", "sugarcane" => "\U0001F96C", "coconut" => "\U0001F965", _ => "\U0001F331" };
}
