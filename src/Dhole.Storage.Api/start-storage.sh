#!/bin/sh
set -eu

# Signatures and scanner output stay local. A clean engine self-test is required
# before advertising readiness; protected uploads always fail closed.
mkdir -p /var/lib/clamav
chown clamav:clamav /var/lib/clamav
rm -f /var/lib/clamav/.dhole-ready
verify_scanner() {
    if printf '%s' 'Dhole Storage scanner readiness' | clamscan --database=/var/lib/clamav --no-summary --infected -; then
        touch /var/lib/clamav/.dhole-ready
    else
        rm -f /var/lib/clamav/.dhole-ready
    fi
}
(
    # Reuse a persistent, valid database immediately on subsequent deployments.
    if test -f /var/lib/clamav/daily.cvd || test -f /var/lib/clamav/daily.cld; then verify_scanner; fi
    while true; do
        if freshclam --foreground; then
            verify_scanner
            sleep 1800
        else
            sleep 60
        fi
    done
) &

exec dotnet Dhole.Storage.Api.dll
