# Household integration

Household reads profile, activity and upcoming releases from the consenting
Jellywatch account with `profile.read`, `activity.read` and `upcoming.read`.
`media.state.write` and `media.rating.write` allow the corresponding updates
under that account. The integration credential is separate from Jellywatch
sign-in and the Jellyfin API key.

1. Register the exact Household callback for `jellywatch` in
   `HOUSEHOLD_REDIRECT_URIS` (comma-separated, no wildcards). `HOUSEHOLD_CLIENT_ID`
   defaults to `household`.
2. Link the account from Household. Jellywatch asks the signed-in user for consent
   and returns a one-time code with PKCE S256. Household exchanges it at
   `POST /api/integrations/household/v1/token`.
3. When Household requests `persistentRefreshGrant: true`, a true response flag
   means the grant has no time-based expiry. The refresh credential remains the
   same across retries. `refreshExpiresIn` remains the legacy lifetime; access
   credentials still expire normally. Unexpired legacy grants can upgrade on renewal.
4. Disconnect in Household or call `POST /api/integrations/household/v1/revoke` to
   revoke the grant. An expired or revoked grant needs fresh consent.

Exact route and data schemas are available under `/swagger`. The test suite checks
the consent exchange, renewal, retry and revocation without a production account.

## En español

Vincula la cuenta desde Household tras registrar la URI de retorno exacta de
`jellywatch` en `HOUSEHOLD_REDIRECT_URIS`. El permiso persistente no caduca por
tiempo; la credencial de acceso sigue siendo temporal y puedes revocar la
autorización al desconectar. Si el permiso anterior ya venció, vincula una vez más.
