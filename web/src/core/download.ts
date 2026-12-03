/**
 * Opens a signed download link. The link answers with "Content-Disposition: attachment", so the
 * browser saves the file and the app stays where it is.
 */
export function openDownload(url: string) {
  window.location.assign(url)
}
