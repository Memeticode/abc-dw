# An Active Directory domain to sign in against, for development and for the tests: Samba as a
# domain controller, which answers LDAP as a Windows one does. It is made anew each time its
# container is: start.sh says what it holds.
FROM alpine:3.24.4
RUN apk add --no-cache samba-dc krb5 openldap-clients openssl ldb-tools py3-python-gssapi
COPY start.sh /start.sh
COPY krb5.conf /etc/krb5.conf
COPY ticket.py /usr/local/bin/ticket
# The scripts are read by a shell that takes a line ending of Windows for part of the line, and a
# clone on Windows gives them those.
RUN sed -i 's/\r$//' /start.sh /etc/krb5.conf /usr/local/bin/ticket && chmod +x /usr/local/bin/ticket
EXPOSE 88 389 636
HEALTHCHECK --interval=2s --timeout=3s --retries=40 CMD LDAPTLS_REQCERT=never ldapsearch -H ldaps://localhost -x -b "" -s base defaultNamingContext > /dev/null 2>&1
ENTRYPOINT ["/bin/sh", "/start.sh"]
