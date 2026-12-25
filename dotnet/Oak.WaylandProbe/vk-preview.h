#ifndef VK_PREVIEW_H_
#define VK_PREVIEW_H_

#include <libplacebo/vulkan.h>
#include <stdint.h>
#include <string.h>
#include <unistd.h>
#include <fcntl.h>

static pl_tex preview_import(pl_vulkan vk, int fd, int width, int height,
                             uint32_t type, uint64_t size,
                             const uint8_t identity[32], VkImage *image,
                             VkDeviceMemory *memory)
{
    const VkImageUsageFlags usage = VK_IMAGE_USAGE_SAMPLED_BIT |
                                    VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT |
                                    VK_IMAGE_USAGE_TRANSFER_SRC_BIT |
                                    VK_IMAGE_USAGE_TRANSFER_DST_BIT;
    VkPhysicalDeviceIDProperties id_properties = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES,
    };
    VkPhysicalDeviceProperties2 device_properties = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2,
        .pNext = &id_properties,
    };
    VkPhysicalDeviceMemoryProperties memory_properties;
    VkExternalMemoryImageCreateInfo external_info = {
        .sType = VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO,
        .handleTypes = VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT,
    };
    VkImageCreateInfo image_info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
        .pNext = &external_info,
        .imageType = VK_IMAGE_TYPE_2D,
        .format = VK_FORMAT_R32G32B32A32_SFLOAT,
        .mipLevels = 1,
        .arrayLayers = 1,
        .samples = VK_SAMPLE_COUNT_1_BIT,
        .tiling = VK_IMAGE_TILING_OPTIMAL,
        .usage = usage,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
        .initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
    };
    VkMemoryRequirements requirements;
    VkImage imported_image = VK_NULL_HANDLE;
    VkDeviceMemory imported_memory = VK_NULL_HANDLE;
    uint32_t queue_family;
    int import_fd;
    pl_tex tex;

    if (image == NULL || memory == NULL)
        return NULL;
    *image = VK_NULL_HANDLE;
    *memory = VK_NULL_HANDLE;
    if (vk == NULL || vk->gpu == NULL || vk->phys_device == VK_NULL_HANDLE ||
        vk->device == VK_NULL_HANDLE || identity == NULL || width <= 0 ||
        height <= 0 || type >= VK_MAX_MEMORY_TYPES)
        return NULL;

    queue_family = vk->queue_graphics.index;
    if (vk->queue_compute.index != queue_family ||
        vk->queue_transfer.index != queue_family)
        return NULL;

    vkGetPhysicalDeviceProperties2(vk->phys_device, &device_properties);
    if (memcmp(id_properties.deviceUUID, identity, VK_UUID_SIZE) != 0 ||
        memcmp(id_properties.driverUUID, identity + VK_UUID_SIZE,
               VK_UUID_SIZE) != 0)
        return NULL;

    vkGetPhysicalDeviceMemoryProperties(vk->phys_device, &memory_properties);
    if (type >= memory_properties.memoryTypeCount ||
        (memory_properties.memoryTypes[type].propertyFlags &
         VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT) == 0)
        return NULL;

    image_info.extent.width = (uint32_t)width;
    image_info.extent.height = (uint32_t)height;
    image_info.extent.depth = 1;
    import_fd = fcntl(fd, F_DUPFD_CLOEXEC, 0);
    if (import_fd < 0)
        return NULL;
    if (vkCreateImage(vk->device, &image_info, NULL, &imported_image) != VK_SUCCESS)
        goto fail;

    vkGetImageMemoryRequirements(vk->device, imported_image, &requirements);
    if (requirements.size != size ||
        (requirements.memoryTypeBits & (UINT32_C(1) << type)) == 0)
        goto fail;

    {
        VkMemoryDedicatedAllocateInfo dedicated_info = {
            .sType = VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO,
            .image = imported_image,
        };
        VkImportMemoryFdInfoKHR import_info = {
            .sType = VK_STRUCTURE_TYPE_IMPORT_MEMORY_FD_INFO_KHR,
            .pNext = &dedicated_info,
            .handleType = VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT,
            .fd = import_fd,
        };
        VkMemoryAllocateInfo allocate_info = {
            .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
            .pNext = &import_info,
            .allocationSize = size,
            .memoryTypeIndex = type,
        };

        if (vkAllocateMemory(vk->device, &allocate_info, NULL,
                             &imported_memory) != VK_SUCCESS)
            goto fail;
    }
    import_fd = -1;

    if (vkBindImageMemory(vk->device, imported_image, imported_memory, 0) != VK_SUCCESS)
        goto fail;

    tex = pl_vulkan_wrap(vk->gpu, pl_vulkan_wrap_params(
        .image = imported_image,
        .aspect = VK_IMAGE_ASPECT_COLOR_BIT,
        .width = width,
        .height = height,
        .depth = 0,
        .format = VK_FORMAT_R32G32B32A32_SFLOAT,
        .usage = usage));
    if (tex == NULL)
        goto fail;

    pl_vulkan_release_ex(vk->gpu, pl_vulkan_release_params(
        .tex = tex,
        .layout = VK_IMAGE_LAYOUT_GENERAL,
        .qf = VK_QUEUE_FAMILY_EXTERNAL));
    *image = imported_image;
    *memory = imported_memory;
    return tex;

fail:
    if (import_fd >= 0)
        (void)close(import_fd);
    if (imported_image != VK_NULL_HANDLE)
        vkDestroyImage(vk->device, imported_image, NULL);
    if (imported_memory != VK_NULL_HANDLE)
        vkFreeMemory(vk->device, imported_memory, NULL);
    return NULL;
}

#endif
