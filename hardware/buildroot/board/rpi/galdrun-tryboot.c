// Sets the Raspberry Pi firmware's one-shot tryboot flag: the next reboot
// starts from tryboot.txt instead of config.txt (galdrun-kernel-update). A
// plain reboot keeps the flag; the kernel only replaces it when the reboot
// command names flags itself (drivers/firmware/raspberrypi.c).
#include <fcntl.h>
#include <stdint.h>
#include <stdio.h>
#include <sys/ioctl.h>
#include <unistd.h>

#define IOCTL_MBOX_PROPERTY _IOWR(100, 0, char*)
#define SET_REBOOT_FLAGS 0x00038064u
#define STATUS_SUCCESS 0x80000000u

int main(void)
{
    // size, request, tag, value buffer size, request size, tryboot flag, end tag
    uint32_t message[7] __attribute__((aligned(16))) = {sizeof(message), 0, SET_REBOOT_FLAGS, 4, 0, 1, 0};
    const int fd = open("/dev/vcio", O_RDWR);
    if (fd < 0 || ioctl(fd, IOCTL_MBOX_PROPERTY, message) < 0 || message[1] != STATUS_SUCCESS)
    {
        perror("galdrun-tryboot: cannot set the tryboot flag");
        return 1;
    }
    close(fd);
    return 0;
}
