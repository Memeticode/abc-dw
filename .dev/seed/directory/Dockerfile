# An Active Directory domain to sign in against, for development and for the tests: Samba as a
# domain controller, which answers LDAP as a Windows one does. It is made anew each time its
# container is: start.sh says what it holds.
FROM alpine:3.24.4
RUN apk add --no-cache samba-dc krb5 openldap-clients openssl
COPY start.sh /start.sh
# The script is read by a shell that takes a line ending of Windows for part of the line, and a
# clone on Windows gives it those.
RUN sed -i 's/\r$//' /start.sh
EXPOSE 389 636
HEALTHCHECK --interval=2s --timeout=3s --retries=40 CMD LDAPTLS_REQCERT=never ldapsearch -H ldaps://localhost -x -b "" -s base defaultNamingContext > /dev/null 2>&1
ENTRYPOINT ["/bin/sh", "/start.sh"]
