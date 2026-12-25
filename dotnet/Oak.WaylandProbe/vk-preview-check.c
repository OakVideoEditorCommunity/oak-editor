// Test-only CPU readback. The editor never calls this comparison path.
#define _POSIX_C_SOURCE 200809L
#include "vk-preview.h"
#include <stdlib.h>

int check_preview(int fd, const uint64_t *info, int w, int h, float *dst)
{
    const char *extension = VK_KHR_EXTERNAL_MEMORY_FD_EXTENSION_NAME;
    struct pl_vulkan_params options = pl_vulkan_default_params;
    options.async_compute = options.async_transfer = false;
    options.extensions = &extension;
    options.num_extensions = 1;
    pl_vulkan vk = pl_vulkan_create(NULL, &options);
    if (!vk) return -1;
    VkImage image = VK_NULL_HANDLE;
    VkDeviceMemory memory = VK_NULL_HANDLE;
    uint8_t wrong[32];
    memcpy(wrong, info, sizeof wrong);
    wrong[0] ^= 1;
    // A failed import must not consume the caller's FD.
    if (preview_import(vk, fd, w, h, info[5], info[4], wrong, &image, &memory)) abort();
    if (preview_import(vk, fd, w, h, info[5], info[4]+1, (const uint8_t *)info, &image, &memory)) abort();
    pl_tex tex = preview_import(vk, fd, w, h, info[5], info[4], (const uint8_t *)info, &image, &memory);
    int result = -2;
    if (tex) {
        result = tex->params.host_readable &&
            pl_tex_download(vk->gpu, pl_tex_transfer_params(.tex = tex, .ptr = dst)) ? 0 : -3;
        pl_gpu_finish(vk->gpu);
        pl_tex_destroy(vk->gpu, &tex);
        vkDestroyImage(vk->device, image, NULL);
        vkFreeMemory(vk->device, memory, NULL);
    }
    pl_vulkan_destroy(&vk);
    return result;
}
