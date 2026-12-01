#include <libgen.h>
#include <limits.h>
#include <mach-o/dyld.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

/* Contents/MacOS must contain only this stub. Managed libraries live beside
   the real host under Contents/Resources/publish. codesign rejects an app
   whose main executable sits next to those libraries.
   OSCARWATCH_PAYLOAD is relative to the stub's folder. */

#ifndef OSCARWATCH_PAYLOAD
#define OSCARWATCH_PAYLOAD "../Resources/publish/OscarWatch"
#endif

#ifndef OSCARWATCH_MISSING
#define OSCARWATCH_MISSING "OscarWatch was unable to find its program files.\n"
#endif

int main(int argc, char **argv) {
    char exe[PATH_MAX];
    uint32_t size = (uint32_t)sizeof(exe);
    if (_NSGetExecutablePath(exe, &size) != 0) {
        return 127;
    }

    char resolved[PATH_MAX];
    if (realpath(exe, resolved) == NULL) {
        return 127;
    }

    char *dir = dirname(resolved);
    char target[PATH_MAX];
    int written = snprintf(target, sizeof(target), "%s/" OSCARWATCH_PAYLOAD, dir);
    if (written < 0 || (size_t)written >= sizeof(target)) {
        return 127;
    }

    char resolved_target[PATH_MAX];
    if (realpath(target, resolved_target) == NULL) {
        fprintf(stderr, OSCARWATCH_MISSING);
        return 127;
    }

    argv[0] = resolved_target;
    execv(resolved_target, argv);
    perror("OscarWatch");
    return 127;
}
