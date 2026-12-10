// Spec docs/specs/bank-web.md BW51 (#370): files a record offers to download (`meta.downloads`, e.g. a payment file's
// pain.001). HttpApiClient implements `download`; the file name comes from Content-Disposition.

/** A downloaded file: its bytes and the name the server gave it (Content-Disposition), or null. */
export interface DownloadedFile {
  blob: Blob;
  fileName: string | null;
}

/** What the record view asks to download a record's file. `HttpApiClient` implements it. */
export interface DownloadClient {
  /** GET `path` (already filled with the record's id) with the token and the company header; a non-2xx rejects with `ApiError`. */
  download(path: string, companyId: string): Promise<DownloadedFile>;
}

/** True when the client can download record files. */
export function isDownloadClient(client: unknown): client is DownloadClient {
  return typeof (client as Partial<DownloadClient> | null)?.download === 'function';
}

/** The file name of a Content-Disposition header (`attachment; filename="X.xml"`, or `filename*=UTF-8''X.xml`), or null. */
export function fileNameFromDisposition(header: string | null): string | null {
  if (!header) return null;
  // RFC 6266: filename* (RFC 5987, percent-encoded with a charset) wins over filename.
  const extended = /filename\*\s*=\s*([^;]+)/i.exec(header);
  if (extended) {
    const value = extended[1]!.trim().replace(/^"(.*)"$/, '$1');
    const quote = value.indexOf("'");
    const second = quote >= 0 ? value.indexOf("'", quote + 1) : -1;
    const encoded = second >= 0 ? value.slice(second + 1) : value;
    try {
      const name = decodeURIComponent(encoded);
      if (name !== '') return name;
    } catch {
      // A malformed encoding falls back on the plain name.
    }
  }
  const plain = /(?:^|;)\s*filename\s*=\s*("((?:[^"\\]|\\.)*)"|[^;]+)/i.exec(header);
  if (!plain) return null;
  const name = plain[2] !== undefined ? plain[2].replace(/\\(.)/g, '$1') : plain[1]!.trim();
  return name === '' ? null : name;
}
