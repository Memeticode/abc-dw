# SQL Server as the tests of linked servers need it, for both ends: a test authority that the
# system trusts, and a certificate for the name abcdw-source-sqlserver that the authority issued,
# which the server presents. A linked server checks the certificate of the server it goes to
# against the authorities the system trusts, so one server reaches the other, encrypted, by that
# name. Everything here is for throwaway containers of the tests only.
FROM mcr.microsoft.com/mssql/server:2025-latest
USER root
RUN mkdir -p /var/opt/abcdw /var/opt/mssql && cd /var/opt/abcdw \
 && openssl req -x509 -newkey rsa:2048 -nodes -days 3650 -subj "/CN=AbcDw test authority" -keyout authority.key -out authority.pem 2>/dev/null \
 && openssl req -newkey rsa:2048 -nodes -subj "/CN=abcdw-source-sqlserver" -keyout server.key -out server.csr 2>/dev/null \
 && printf "subjectAltName=DNS:abcdw-source-sqlserver\nextendedKeyUsage=serverAuth\n" > server.ext \
 && openssl x509 -req -in server.csr -CA authority.pem -CAkey authority.key -CAcreateserial -days 3650 -extfile server.ext -out server.pem 2>/dev/null \
 && cp authority.pem /usr/local/share/ca-certificates/abcdw-test-authority.crt && update-ca-certificates >/dev/null \
 && printf "[network]\ntlscert = /var/opt/abcdw/server.pem\ntlskey = /var/opt/abcdw/server.key\n" > /var/opt/mssql/mssql.conf \
 && chown -R mssql /var/opt/abcdw /var/opt/mssql && chmod 600 /var/opt/abcdw/*.key
USER mssql
