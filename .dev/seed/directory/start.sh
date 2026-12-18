#!/bin/sh
# Makes the domain ABCDW (abcdw.test) the first time the container starts, with a few people and
# groups, and then serves it. Every password here is for this throwaway container alone.
#
#   people   ana     ana_dev_only     in AbcDw Engineers
#            ben     ben_dev_only     in none of the groups
#            carla   carla_dev_only   in AbcDw Administrators and AbcDw Consumers
#            dee     dee_dev_only     in Data Team, which is itself in AbcDw Engineers
#            eve     eve_dev_only     disabled
#            finn    finn_dev_only    has to change the password before signing in anywhere
#   groups   AbcDw Administrators, AbcDw Engineers, AbcDw Consumers, Data Team
#   services svc-abcdw   svc-abcdw_dev_only   the account that reads the tickets browsers send: registered
#                                             for HTTP/abcdw.abcdw.test and HTTP/localhost, with tickets in AES
#            svc-old     svc-old_dev_only     registered for HTTP/old.abcdw.test and left as a domain makes
#                                             an account, which gets its tickets the older way (RC4)
#
# "ticket ana" in the container prints the ticket a browser on a PC of the domain would send for ana.
#
# The domain's own administrator is Administrator, password Admin_dev_only1.
set -e

tls=/var/lib/samba/private/tls

if [ ! -f /var/lib/samba/private/sam.ldb ]; then
  rm -f /etc/samba/smb.conf

  # What a domain controller keeps of who may read its files is kept in a file here, since a
  # container may not write it to the file system.
  samba-tool domain provision \
    --realm=ABCDW.TEST --domain=ABCDW --server-role=dc --dns-backend=SAMBA_INTERNAL \
    --adminpass='Admin_dev_only1' --host-name=dc \
    --option="vfs objects = dfs_samba4 acl_xattr xattr_tdb" > /tmp/provision.log 2>&1 \
    || { cat /tmp/provision.log; exit 1; }

  # A certificate for the encrypted port, from an authority of this container's own, good for the
  # names the container is reached by: its own, and this machine's when the port is published.
  mkdir -p "$tls"
  openssl req -x509 -newkey rsa:2048 -nodes -days 3650 \
    -subj "/CN=AbcDw development directory authority" \
    -addext "basicConstraints=critical,CA:TRUE" -addext "keyUsage=critical,keyCertSign,cRLSign" \
    -keyout "$tls/ca.key" -out "$tls/ca.pem" 2> /dev/null
  openssl req -newkey rsa:2048 -nodes -subj "/CN=dc.abcdw.test" \
    -keyout "$tls/key.pem" -out "$tls/host.csr" 2> /dev/null
  printf 'subjectAltName=DNS:dc.abcdw.test,DNS:localhost,IP:127.0.0.1\nextendedKeyUsage=serverAuth\n' > "$tls/host.ext"
  openssl x509 -req -in "$tls/host.csr" -CA "$tls/ca.pem" -CAkey "$tls/ca.key" -CAcreateserial \
    -days 3650 -extfile "$tls/host.ext" -out "$tls/cert.pem" 2> /dev/null
  chmod 600 "$tls/key.pem" "$tls/ca.key"
  sed -i "s|\[global\]|[global]\n\ttls enabled = yes\n\ttls keyfile = $tls/key.pem\n\ttls certfile = $tls/cert.pem\n\ttls cafile = $tls/ca.pem|" /etc/samba/smb.conf

  # Passwords as short and as old as the ones above are, so that nothing here runs out.
  samba-tool domain passwordsettings set \
    --complexity=off --min-pwd-length=1 --min-pwd-age=0 --max-pwd-age=0 --history-length=0 > /dev/null

  for person in ana ben carla dee eve finn; do
    samba-tool user create "$person" "${person}_dev_only" > /dev/null
  done
  for group in 'AbcDw Administrators' 'AbcDw Engineers' 'AbcDw Consumers' 'Data Team'; do
    samba-tool group add "$group" > /dev/null
  done
  samba-tool group addmembers 'AbcDw Engineers' ana > /dev/null
  samba-tool group addmembers 'AbcDw Administrators' carla > /dev/null
  samba-tool group addmembers 'AbcDw Consumers' carla > /dev/null
  samba-tool group addmembers 'Data Team' dee > /dev/null
  samba-tool group addmembers 'AbcDw Engineers' 'Data Team' > /dev/null
  samba-tool user disable eve > /dev/null
  samba-tool user setpassword finn --newpassword=finn_dev_only --must-change-at-next-login > /dev/null

  # The account whose key reads the tickets browsers send. The domain is told which addresses are
  # a service of the account, and that the account takes tickets encrypted with AES (the two
  # boxes for AES in Active Directory Users and Computers). The other account is told nothing of
  # how its tickets are encrypted.
  samba-tool user create svc-abcdw svc-abcdw_dev_only > /dev/null
  samba-tool spn add HTTP/abcdw.abcdw.test svc-abcdw > /dev/null
  samba-tool spn add HTTP/localhost svc-abcdw > /dev/null
  samba-tool user create svc-old svc-old_dev_only > /dev/null
  samba-tool spn add HTTP/old.abcdw.test svc-old > /dev/null
  ldbmodify -H /var/lib/samba/private/sam.ldb > /dev/null <<EOF
dn: CN=svc-abcdw,CN=Users,DC=abcdw,DC=test
changetype: modify
replace: msDS-SupportedEncryptionTypes
msDS-SupportedEncryptionTypes: 24
EOF
  echo "The domain abcdw.test is made."
fi

exec samba --interactive --no-process-group
