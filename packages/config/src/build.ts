declare const SHOPPER_VERSION: string;
declare const GIT_SHA: string;
declare const BUILD_DATE: string;
declare const SCHEMA_VERSION: number;
declare const SYNC_PROTOCOL: number;
declare const ARCHIVE_FORMAT: number;
declare const TILL_DOWNLOAD_URL: string;
declare const BOX_DOWNLOAD_BASE: string;
declare const TILL_UPDATE_URL: string;
declare const TILL_MANUAL_ONLY: boolean;
declare const TILL_UPSTREAM: string;
declare const SENTRY_DSN: string;
declare const LICENCE_ISSUER: string;
declare const RELEASE_KEY: string;

export const buildInfo = Object.freeze({
  version: SHOPPER_VERSION,
  gitSha: GIT_SHA,
  buildDate: BUILD_DATE,
  schemaVersion: SCHEMA_VERSION,
  syncProtocol: SYNC_PROTOCOL,
  archiveFormat: ARCHIVE_FORMAT,
  tillDownloadUrl: TILL_DOWNLOAD_URL,
  boxDownloadBase: BOX_DOWNLOAD_BASE,
  tillUpdateUrl: TILL_UPDATE_URL,
  tillManualOnly: TILL_MANUAL_ONLY,
  tillUpstream: TILL_UPSTREAM,
  sentryDsn: SENTRY_DSN,
  licenceIssuer: LICENCE_ISSUER,
  releaseKey: RELEASE_KEY,
});
