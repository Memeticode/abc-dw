# What a run of the tests does first on Windows, before it starts its servers: it looks at
# the memory of the machine Docker runs in, and frees that machine's caches when too little
# of its free memory is in large pieces.
#
# On Windows, Docker runs in a virtual machine, and every connection a test makes to a server
# in a container is carried into that machine by a Hyper-V socket. For each new one the
# machine's kernel needs 512 KB of memory in one piece. A machine that has run tests for an
# hour or so has its memory full of what it remembers of files, millions of names among it,
# and what is free is in small pieces. The kernel then refuses the socket ("page allocation
# failure: order:7" from hvs_probe in its log), and the test sees a connection that was
# established and then closed by the other end. Freeing the caches loses nothing: the
# machine reads again what it needs.
#
# It is run as root in a container that may write the kernel's settings, which is all it
# needs of the machine. It says what it found and what it did in one line.

# How much of the free memory is to be in pieces of 512 KB or more, in megabytes. Measured
# where this was written: 360 in a machine that refused connections, and about 2,000 and
# 7,000 in one that did not.
enough=1024

in_large_pieces() {
    # A line of buddyinfo has, from its fifth word on, how many free pieces there are of one
    # page, of two, of four, and so on.
    awk -v page="$(getconf PAGESIZE)" '
        { for (word = 5; word <= NF; word++) { piece = page * 2 ^ (word - 5); if (piece >= 524288) bytes += $word * piece } }
        END { printf "%d", bytes / 1048576 }' /proc/buddyinfo
}

had=$(in_large_pieces)
if [ "$had" -ge "$enough" ]; then
    echo "Docker's machine has $had MB of free memory in pieces of 512 KB or more, which new connections need. Its caches were left as they are."
    exit 0
fi

began=$(date +%s)
sync
echo 3 > /proc/sys/vm/drop_caches || exit 1
echo "Docker's machine had $had MB of free memory in pieces of 512 KB or more, which new connections need. Its caches were freed in $(( $(date +%s) - began )) s, and it has $(in_large_pieces) MB now."
