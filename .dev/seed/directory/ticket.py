#!/usr/bin/env python3
"""Prints the ticket a browser on a PC of the domain sends for someone who is signed in to Windows.

    ticket ana                                      a ticket of ana for HTTP/abcdw.abcdw.test
    ticket ana ana_dev_only                         the same, with her password said
    ticket ana ana_dev_only HTTP@old.abcdw.test     a ticket for another service

What is printed is what follows "Authorization: Negotiate " when a browser answers a host that
asked for its ticket. There is no PC of the domain here, so this stands in for one: it signs in
to the domain as the person, asks it for a ticket for the service, and wraps the ticket as
browsers do. Each run makes a ticket of its own, and a ticket is taken once.
"""
import base64
import os
import subprocess
import sys
import tempfile

import gssapi

if len(sys.argv) < 2:
    sys.exit(__doc__)

person = sys.argv[1]
password = sys.argv[2] if len(sys.argv) > 2 else f"{person}_dev_only"
service = sys.argv[3] if len(sys.argv) > 3 else "HTTP@abcdw.abcdw.test"

with tempfile.TemporaryDirectory() as folder:
    # The tickets of this run alone, which go with the folder.
    os.environ["KRB5CCNAME"] = f"FILE:{folder}/tickets"
    signed_in = subprocess.run(["kinit", person], input=password.encode(), capture_output=True)
    if signed_in.returncode != 0:
        sys.exit(f"The domain did not sign {person} in: {signed_in.stderr.decode().strip()}")

    # As browsers ask: an offer of ways to say who one is (SPNEGO), with Kerberos begun.
    context = gssapi.SecurityContext(
        name=gssapi.Name(service, gssapi.NameType.hostbased_service),
        usage="initiate",
        mech=gssapi.OID.from_int_seq("1.3.6.1.5.5.2"),
    )
    print(base64.b64encode(context.step()).decode())
