import Foundation

/// Text shared from the phone with "Send to computer": a link opens in the browser, anything else
/// goes on the clipboard.
public enum SharedText {
    /// The link to open: only when the text is one http or https link, perhaps with a title
    /// around it ("Article title https://…", as some apps share). Never another kind of link
    /// (file:, javascript:, an app's own): any app on the phone can start a share, so only a web
    /// page opens by itself.
    public static func link(in text: String) -> URL? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        let pattern = try! NSRegularExpression(pattern: #"https?://\S+"#, options: [.caseInsensitive])
        let matches = pattern.matches(in: trimmed, range: NSRange(trimmed.startIndex..., in: trimmed))
        guard matches.count == 1, let range = Range(matches[0].range, in: trimmed) else { return nil }
        var candidate = String(trimmed[range])
        guard trimmed.count - candidate.count <= 200 else { return nil } // a paragraph with a link in it: text
        // Punctuation that ends the sentence, not the link.
        while let last = candidate.last, ".,;:!?\"'".contains(last) { candidate.removeLast() }
        guard let url = URL(string: candidate), let scheme = url.scheme?.lowercased(),
              scheme == "http" || scheme == "https", let host = url.host, !host.isEmpty else { return nil }
        return url
    }
}
