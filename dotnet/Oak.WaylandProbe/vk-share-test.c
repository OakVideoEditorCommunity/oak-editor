#define _POSIX_C_SOURCE 200809L

#include <errno.h>
#include <float.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <vulkan/vulkan.h>

enum {
    SLOT_COUNT = 3,
    IMAGE_WIDTH = 5,
    IMAGE_HEIGHT = 3,
    PIXEL_COUNT = IMAGE_WIDTH * IMAGE_HEIGHT,
};

#define FENCE_TIMEOUT_NS UINT64_C(5000000000)
#define READBACK_SIZE ((VkDeviceSize)PIXEL_COUNT * 4 * sizeof(float))

struct device {
    VkDevice handle;
    VkQueue queue;
    VkCommandPool command_pool;
    VkCommandBuffer commands[SLOT_COUNT];
    PFN_vkGetMemoryFdKHR get_memory_fd;
    PFN_vkGetSemaphoreFdKHR get_semaphore_fd;
    PFN_vkImportSemaphoreFdKHR import_semaphore_fd;
};

struct slot {
    VkImage producer_image;
    VkImage consumer_image;
    VkDeviceMemory producer_memory;
    VkDeviceMemory consumer_memory;
    int memory_fd;

    VkSemaphore producer_ready;
    VkSemaphore consumer_ready;
    int ready_fd;
    VkSemaphore consumer_released;
    VkSemaphore producer_released;
    int released_fd;

    VkBuffer readback;
    VkDeviceMemory readback_memory;
    VkFence producer_fence;
    VkFence consumer_fence;
};

struct context {
    VkInstance instance;
    VkPhysicalDevice physical;
    uint32_t queue_family;
    struct device producer;
    struct device consumer;
    struct slot slots[SLOT_COUNT];
};

static int fail_vk(const char *operation, VkResult result)
{
    fprintf(stderr, "FAIL: %s: VkResult %d\n", operation, (int)result);
    return 1;
}

static int fail_message(const char *message)
{
    fprintf(stderr, "FAIL: %s\n", message);
    return 1;
}

static int skip_machine(const char *reason)
{
    fprintf(stderr, "SKIP: %s\n", reason);
    return 77;
}

static int close_owned_fd(int *fd)
{
    int result = 0;

    if (*fd >= 0) {
        if (close(*fd) != 0) {
            fprintf(stderr, "FAIL: close(fd %d): %s\n", *fd, strerror(errno));
            result = 1;
        }
        *fd = -1;
    }
    return result;
}

static int device_extensions_supported(VkPhysicalDevice physical)
{
    VkResult vk_result;
    VkExtensionProperties *extensions = NULL;
    uint32_t count = 0;
    uint32_t i;
    int memory_fd = 0;
    int semaphore_fd = 0;
    int result = 77;

    vk_result = vkEnumerateDeviceExtensionProperties(physical, NULL, &count, NULL);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkEnumerateDeviceExtensionProperties(count)", vk_result);
    if (count == 0)
        return 77;

    extensions = calloc(count, sizeof(*extensions));
    if (extensions == NULL)
        return fail_message("allocating device extension properties");
    vk_result = vkEnumerateDeviceExtensionProperties(physical, NULL, &count, extensions);
    if (vk_result != VK_SUCCESS) {
        result = fail_vk("vkEnumerateDeviceExtensionProperties(list)", vk_result);
        goto out;
    }

    for (i = 0; i < count; ++i) {
        if (strcmp(extensions[i].extensionName,
                   VK_KHR_EXTERNAL_MEMORY_FD_EXTENSION_NAME) == 0)
            memory_fd = 1;
        if (strcmp(extensions[i].extensionName,
                   VK_KHR_EXTERNAL_SEMAPHORE_FD_EXTENSION_NAME) == 0)
            semaphore_fd = 1;
    }
    if (memory_fd && semaphore_fd)
        result = 0;

out:
    free(extensions);
    return result;
}

static int check_physical_device(VkPhysicalDevice physical, uint32_t *queue_family)
{
    const VkFormatFeatureFlags required_features =
        VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT |
        VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BIT |
        VK_FORMAT_FEATURE_TRANSFER_SRC_BIT |
        VK_FORMAT_FEATURE_TRANSFER_DST_BIT;
    const VkExternalMemoryFeatureFlags required_memory_features =
        VK_EXTERNAL_MEMORY_FEATURE_EXPORTABLE_BIT |
        VK_EXTERNAL_MEMORY_FEATURE_IMPORTABLE_BIT;
    VkPhysicalDeviceProperties properties;
    VkFormatProperties format_properties;
    VkPhysicalDeviceExternalImageFormatInfo external_image_info = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_EXTERNAL_IMAGE_FORMAT_INFO,
        .handleType = VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT,
    };
    VkPhysicalDeviceImageFormatInfo2 image_info = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_IMAGE_FORMAT_INFO_2,
        .pNext = &external_image_info,
        .format = VK_FORMAT_R32G32B32A32_SFLOAT,
        .type = VK_IMAGE_TYPE_2D,
        .tiling = VK_IMAGE_TILING_OPTIMAL,
        .usage = VK_IMAGE_USAGE_SAMPLED_BIT |
                 VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT |
                 VK_IMAGE_USAGE_TRANSFER_SRC_BIT |
                 VK_IMAGE_USAGE_TRANSFER_DST_BIT,
    };
    VkExternalImageFormatProperties external_image_properties = {
        .sType = VK_STRUCTURE_TYPE_EXTERNAL_IMAGE_FORMAT_PROPERTIES,
    };
    VkImageFormatProperties2 image_properties = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_FORMAT_PROPERTIES_2,
        .pNext = &external_image_properties,
    };
    VkPhysicalDeviceExternalSemaphoreInfo semaphore_info = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_EXTERNAL_SEMAPHORE_INFO,
        .handleType = VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_OPAQUE_FD_BIT,
    };
    VkExternalSemaphoreProperties semaphore_properties = {
        .sType = VK_STRUCTURE_TYPE_EXTERNAL_SEMAPHORE_PROPERTIES,
    };
    VkQueueFamilyProperties *families = NULL;
    VkResult vk_result;
    uint32_t family_count = 0;
    uint32_t i;
    int result;

    vkGetPhysicalDeviceProperties(physical, &properties);
    if (properties.apiVersion < VK_API_VERSION_1_2)
        return 77;

    result = device_extensions_supported(physical);
    if (result != 0)
        return result;

    vkGetPhysicalDeviceFormatProperties(physical, VK_FORMAT_R32G32B32A32_SFLOAT,
                                        &format_properties);
    if ((format_properties.optimalTilingFeatures & required_features) != required_features)
        return 77;

    vk_result = vkGetPhysicalDeviceImageFormatProperties2(physical, &image_info,
                                                           &image_properties);
    if (vk_result == VK_ERROR_FORMAT_NOT_SUPPORTED)
        return 77;
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkGetPhysicalDeviceImageFormatProperties2", vk_result);
    if ((external_image_properties.externalMemoryProperties.externalMemoryFeatures &
         required_memory_features) != required_memory_features)
        return 77;
    if ((external_image_properties.externalMemoryProperties.compatibleHandleTypes &
         VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT) == 0)
        return 77;
    if (image_properties.imageFormatProperties.maxExtent.width < IMAGE_WIDTH ||
        image_properties.imageFormatProperties.maxExtent.height < IMAGE_HEIGHT ||
        image_properties.imageFormatProperties.maxMipLevels < 1 ||
        image_properties.imageFormatProperties.maxArrayLayers < 1 ||
        (image_properties.imageFormatProperties.sampleCounts &
         VK_SAMPLE_COUNT_1_BIT) == 0)
        return 77;

    vkGetPhysicalDeviceExternalSemaphoreProperties(physical, &semaphore_info,
                                                    &semaphore_properties);
    if ((semaphore_properties.externalSemaphoreFeatures &
         (VK_EXTERNAL_SEMAPHORE_FEATURE_EXPORTABLE_BIT |
          VK_EXTERNAL_SEMAPHORE_FEATURE_IMPORTABLE_BIT)) !=
        (VK_EXTERNAL_SEMAPHORE_FEATURE_EXPORTABLE_BIT |
         VK_EXTERNAL_SEMAPHORE_FEATURE_IMPORTABLE_BIT))
        return 77;
    if ((semaphore_properties.compatibleHandleTypes &
         VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_OPAQUE_FD_BIT) == 0)
        return 77;

    vkGetPhysicalDeviceQueueFamilyProperties(physical, &family_count, NULL);
    if (family_count == 0)
        return 77;
    families = calloc(family_count, sizeof(*families));
    if (families == NULL)
        return fail_message("allocating queue family properties");
    vkGetPhysicalDeviceQueueFamilyProperties(physical, &family_count, families);

    result = 77;
    for (i = 0; i < family_count; ++i) {
        if (families[i].queueCount > 0 &&
            (families[i].queueFlags & VK_QUEUE_GRAPHICS_BIT) != 0) {
            *queue_family = i;
            result = 0;
            break;
        }
    }
    free(families);
    return result;
}

static int create_instance(struct context *context)
{
    VkApplicationInfo application_info = {
        .sType = VK_STRUCTURE_TYPE_APPLICATION_INFO,
        .pApplicationName = "vk-share-test",
        .applicationVersion = 1,
        .apiVersion = VK_API_VERSION_1_2,
    };
    VkInstanceCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO,
        .pApplicationInfo = &application_info,
    };
    VkResult vk_result = vkCreateInstance(&create_info, NULL, &context->instance);

    if (vk_result == VK_ERROR_INCOMPATIBLE_DRIVER)
        return 77;
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkCreateInstance(VK_API_VERSION_1_2)", vk_result);
    return 0;
}

static int select_physical_device(struct context *context)
{
    VkPhysicalDevice *physicals = NULL;
    VkResult vk_result;
    uint32_t count = 0;
    uint32_t i;
    int result = 77;

    vk_result = vkEnumeratePhysicalDevices(context->instance, &count, NULL);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkEnumeratePhysicalDevices(count)", vk_result);
    if (count == 0)
        return 77;

    physicals = calloc(count, sizeof(*physicals));
    if (physicals == NULL)
        return fail_message("allocating physical device list");
    vk_result = vkEnumeratePhysicalDevices(context->instance, &count, physicals);
    if (vk_result != VK_SUCCESS) {
        result = fail_vk("vkEnumeratePhysicalDevices(list)", vk_result);
        goto out;
    }

    for (i = 0; i < count; ++i) {
        uint32_t queue_family = 0;
        int check = check_physical_device(physicals[i], &queue_family);

        if (check == 1) {
            result = 1;
            goto out;
        }
        if (check == 0) {
            context->physical = physicals[i];
            context->queue_family = queue_family;
            result = 0;
            goto out;
        }
    }

out:
    free(physicals);
    return result;
}

static int create_logical_device(struct context *context, struct device *device)
{
    const char *const extensions[] = {
        VK_KHR_EXTERNAL_MEMORY_FD_EXTENSION_NAME,
        VK_KHR_EXTERNAL_SEMAPHORE_FD_EXTENSION_NAME,
    };
    float priority = 1.0f;
    VkDeviceQueueCreateInfo queue_info = {
        .sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO,
        .queueFamilyIndex = context->queue_family,
        .queueCount = 1,
        .pQueuePriorities = &priority,
    };
    VkDeviceCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO,
        .queueCreateInfoCount = 1,
        .pQueueCreateInfos = &queue_info,
        .enabledExtensionCount = 2,
        .ppEnabledExtensionNames = extensions,
    };
    VkResult vk_result = vkCreateDevice(context->physical, &create_info, NULL,
                                        &device->handle);

    if (vk_result == VK_ERROR_EXTENSION_NOT_PRESENT)
        return 77;
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkCreateDevice", vk_result);

    device->get_memory_fd = (PFN_vkGetMemoryFdKHR)
        vkGetDeviceProcAddr(device->handle, "vkGetMemoryFdKHR");
    device->get_semaphore_fd = (PFN_vkGetSemaphoreFdKHR)
        vkGetDeviceProcAddr(device->handle, "vkGetSemaphoreFdKHR");
    device->import_semaphore_fd = (PFN_vkImportSemaphoreFdKHR)
        vkGetDeviceProcAddr(device->handle, "vkImportSemaphoreFdKHR");
    if (device->get_memory_fd == NULL || device->get_semaphore_fd == NULL ||
        device->import_semaphore_fd == NULL)
        return 77;

    vkGetDeviceQueue(device->handle, context->queue_family, 0, &device->queue);
    return 0;
}

static int create_command_resources(struct context *context)
{
    struct device *devices[] = { &context->producer, &context->consumer };
    size_t i;
    uint32_t slot_index;

    for (i = 0; i < 2; ++i) {
        VkCommandPoolCreateInfo pool_info = {
            .sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO,
            .flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT,
            .queueFamilyIndex = context->queue_family,
        };
        VkCommandBufferAllocateInfo allocate_info = {
            .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
            .commandPool = VK_NULL_HANDLE,
            .level = VK_COMMAND_BUFFER_LEVEL_PRIMARY,
            .commandBufferCount = SLOT_COUNT,
        };
        VkResult vk_result = vkCreateCommandPool(devices[i]->handle, &pool_info, NULL,
                                                 &devices[i]->command_pool);
        if (vk_result != VK_SUCCESS)
            return fail_vk("vkCreateCommandPool", vk_result);

        allocate_info.commandPool = devices[i]->command_pool;
        vk_result = vkAllocateCommandBuffers(devices[i]->handle, &allocate_info,
                                             devices[i]->commands);
        if (vk_result != VK_SUCCESS)
            return fail_vk("vkAllocateCommandBuffers", vk_result);
    }

    for (slot_index = 0; slot_index < SLOT_COUNT; ++slot_index) {
        VkFenceCreateInfo fence_info = {
            .sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO,
        };
        struct slot *slot = &context->slots[slot_index];
        VkResult vk_result = vkCreateFence(context->producer.handle, &fence_info, NULL,
                                           &slot->producer_fence);
        if (vk_result != VK_SUCCESS)
            return fail_vk("vkCreateFence(producer)", vk_result);
        vk_result = vkCreateFence(context->consumer.handle, &fence_info, NULL,
                                  &slot->consumer_fence);
        if (vk_result != VK_SUCCESS)
            return fail_vk("vkCreateFence(consumer)", vk_result);
    }
    return 0;
}

static int create_external_image(struct device *device, VkImage *image)
{
    VkExternalMemoryImageCreateInfo external_info = {
        .sType = VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO,
        .handleTypes = VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT,
    };
    VkImageCreateInfo image_info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
        .pNext = &external_info,
        .imageType = VK_IMAGE_TYPE_2D,
        .format = VK_FORMAT_R32G32B32A32_SFLOAT,
        .extent = { IMAGE_WIDTH, IMAGE_HEIGHT, 1 },
        .mipLevels = 1,
        .arrayLayers = 1,
        .samples = VK_SAMPLE_COUNT_1_BIT,
        .tiling = VK_IMAGE_TILING_OPTIMAL,
        .usage = VK_IMAGE_USAGE_SAMPLED_BIT |
                 VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT |
                 VK_IMAGE_USAGE_TRANSFER_SRC_BIT |
                 VK_IMAGE_USAGE_TRANSFER_DST_BIT,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
        .initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
    };
    VkResult vk_result = vkCreateImage(device->handle, &image_info, NULL, image);

    if (vk_result == VK_ERROR_FORMAT_NOT_SUPPORTED)
        return 77;
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkCreateImage(external RGBA32F)", vk_result);
    return 0;
}

static int create_shared_memory(struct context *context, struct slot *slot)
{
    VkMemoryRequirements producer_requirements;
    VkMemoryRequirements consumer_requirements;
    VkMemoryDedicatedAllocateInfo producer_dedicated = {
        .sType = VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO,
        .image = slot->producer_image,
    };
    VkExportMemoryAllocateInfo export_info = {
        .sType = VK_STRUCTURE_TYPE_EXPORT_MEMORY_ALLOCATE_INFO,
        .pNext = &producer_dedicated,
        .handleTypes = VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT,
    };
    VkMemoryAllocateInfo allocate_info = {
        .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
        .pNext = &export_info,
    };
    VkResult vk_result;
    uint32_t common_types;
    uint32_t type_index;
    int import_fd;

    vkGetImageMemoryRequirements(context->producer.handle, slot->producer_image,
                                 &producer_requirements);
    vkGetImageMemoryRequirements(context->consumer.handle, slot->consumer_image,
                                 &consumer_requirements);
    if (producer_requirements.size != consumer_requirements.size)
        return 77;

    common_types = producer_requirements.memoryTypeBits &
                   consumer_requirements.memoryTypeBits;
    for (type_index = 0; type_index < 32; ++type_index) {
        if ((common_types & (UINT32_C(1) << type_index)) != 0)
            break;
    }
    if (type_index == 32)
        return 77;

    allocate_info.allocationSize = producer_requirements.size;
    allocate_info.memoryTypeIndex = type_index;
    vk_result = vkAllocateMemory(context->producer.handle, &allocate_info, NULL,
                                 &slot->producer_memory);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkAllocateMemory(producer dedicated export)", vk_result);
    vk_result = vkBindImageMemory(context->producer.handle, slot->producer_image,
                                  slot->producer_memory, 0);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkBindImageMemory(producer)", vk_result);

    {
        VkMemoryGetFdInfoKHR get_fd_info = {
            .sType = VK_STRUCTURE_TYPE_MEMORY_GET_FD_INFO_KHR,
            .memory = slot->producer_memory,
            .handleType = VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT,
        };
        vk_result = context->producer.get_memory_fd(context->producer.handle,
                                                    &get_fd_info, &slot->memory_fd);
    }
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkGetMemoryFdKHR(OPAQUE_FD)", vk_result);
    if (slot->memory_fd < 0)
        return fail_message("vkGetMemoryFdKHR returned a negative descriptor");

    /* Keep the export descriptor owned by the slot; Vulkan consumes this duplicate. */
    import_fd = dup(slot->memory_fd);
    if (import_fd < 0)
        return fail_message("dup(exported memory fd)");

    {
        VkMemoryDedicatedAllocateInfo consumer_dedicated = {
            .sType = VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO,
            .image = slot->consumer_image,
        };
        VkImportMemoryFdInfoKHR import_info = {
            .sType = VK_STRUCTURE_TYPE_IMPORT_MEMORY_FD_INFO_KHR,
            .pNext = &consumer_dedicated,
            .handleType = VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT,
            .fd = import_fd,
        };
        VkMemoryAllocateInfo import_allocate_info = {
            .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
            .pNext = &import_info,
            .allocationSize = producer_requirements.size,
            .memoryTypeIndex = type_index,
        };
        vk_result = vkAllocateMemory(context->consumer.handle, &import_allocate_info,
                                     NULL, &slot->consumer_memory);
    }
    if (vk_result != VK_SUCCESS) {
        (void)close(import_fd);
        return fail_vk("vkAllocateMemory(consumer dedicated import)", vk_result);
    }
    import_fd = -1;

    vk_result = vkBindImageMemory(context->consumer.handle, slot->consumer_image,
                                  slot->consumer_memory, 0);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkBindImageMemory(consumer)", vk_result);
    return 0;
}

static int create_readback_buffer(struct context *context, struct slot *slot)
{
    VkBufferCreateInfo buffer_info = {
        .sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
        .size = READBACK_SIZE,
        .usage = VK_BUFFER_USAGE_TRANSFER_DST_BIT,
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
    };
    VkMemoryRequirements requirements;
    VkPhysicalDeviceMemoryProperties memory_properties;
    VkResult vk_result = vkCreateBuffer(context->consumer.handle, &buffer_info, NULL,
                                        &slot->readback);
    uint32_t type_index;

    if (vk_result != VK_SUCCESS)
        return fail_vk("vkCreateBuffer(test readback)", vk_result);
    vkGetBufferMemoryRequirements(context->consumer.handle, slot->readback, &requirements);
    vkGetPhysicalDeviceMemoryProperties(context->physical, &memory_properties);

    for (type_index = 0; type_index < memory_properties.memoryTypeCount; ++type_index) {
        VkMemoryPropertyFlags wanted = VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                                       VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
        if ((requirements.memoryTypeBits & (UINT32_C(1) << type_index)) != 0 &&
            (memory_properties.memoryTypes[type_index].propertyFlags & wanted) == wanted)
            break;
    }
    if (type_index == memory_properties.memoryTypeCount)
        return 77;

    {
        VkMemoryAllocateInfo allocate_info = {
            .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
            .allocationSize = requirements.size,
            .memoryTypeIndex = type_index,
        };
        vk_result = vkAllocateMemory(context->consumer.handle, &allocate_info, NULL,
                                     &slot->readback_memory);
    }
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkAllocateMemory(test readback)", vk_result);
    vk_result = vkBindBufferMemory(context->consumer.handle, slot->readback,
                                   slot->readback_memory, 0);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkBindBufferMemory(test readback)", vk_result);
    return 0;
}

static int create_exportable_semaphore(struct device *device, VkSemaphore *semaphore)
{
    VkExportSemaphoreCreateInfo export_info = {
        .sType = VK_STRUCTURE_TYPE_EXPORT_SEMAPHORE_CREATE_INFO,
        .handleTypes = VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_OPAQUE_FD_BIT,
    };
    VkSemaphoreCreateInfo create_info = {
        .sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO,
        .pNext = &export_info,
    };
    VkResult vk_result = vkCreateSemaphore(device->handle, &create_info, NULL, semaphore);

    if (vk_result != VK_SUCCESS)
        return fail_vk("vkCreateSemaphore(exportable binary)", vk_result);
    return 0;
}

static int export_semaphore(struct device *device, VkSemaphore semaphore, int *fd)
{
    VkSemaphoreGetFdInfoKHR get_fd_info = {
        .sType = VK_STRUCTURE_TYPE_SEMAPHORE_GET_FD_INFO_KHR,
        .semaphore = semaphore,
        .handleType = VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_OPAQUE_FD_BIT,
    };
    VkResult vk_result = device->get_semaphore_fd(device->handle, &get_fd_info, fd);

    if (vk_result != VK_SUCCESS)
        return fail_vk("vkGetSemaphoreFdKHR(OPAQUE_FD)", vk_result);
    if (*fd < 0)
        return fail_message("vkGetSemaphoreFdKHR returned a negative descriptor");
    return 0;
}

static int import_semaphore_permanently(struct device *device, VkSemaphore semaphore,
                                        int export_fd)
{
    int import_fd = dup(export_fd);
    VkImportSemaphoreFdInfoKHR import_info = {
        .sType = VK_STRUCTURE_TYPE_IMPORT_SEMAPHORE_FD_INFO_KHR,
        .semaphore = semaphore,
        .flags = 0,
        .handleType = VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_OPAQUE_FD_BIT,
        .fd = import_fd,
    };
    VkResult vk_result;

    if (import_fd < 0)
        return fail_message("dup(exported semaphore fd)");

    /* flags == 0 makes this import permanent; the duplicate becomes Vulkan-owned. */
    vk_result = device->import_semaphore_fd(device->handle, &import_info);
    if (vk_result != VK_SUCCESS) {
        (void)close(import_fd);
        return fail_vk("vkImportSemaphoreFdKHR(permanent)", vk_result);
    }
    import_fd = -1;
    return 0;
}

static int create_slot_semaphores(struct context *context, struct slot *slot)
{
    int result;

    result = create_exportable_semaphore(&context->producer, &slot->producer_ready);
    if (result != 0)
        return result;
    result = create_exportable_semaphore(&context->consumer, &slot->consumer_ready);
    if (result != 0)
        return result;
    result = export_semaphore(&context->producer, slot->producer_ready, &slot->ready_fd);
    if (result != 0)
        return result;
    result = import_semaphore_permanently(&context->consumer, slot->consumer_ready,
                                          slot->ready_fd);
    if (result != 0)
        return result;

    result = create_exportable_semaphore(&context->consumer, &slot->consumer_released);
    if (result != 0)
        return result;
    result = create_exportable_semaphore(&context->producer, &slot->producer_released);
    if (result != 0)
        return result;
    result = export_semaphore(&context->consumer, slot->consumer_released,
                              &slot->released_fd);
    if (result != 0)
        return result;
    return import_semaphore_permanently(&context->producer, slot->producer_released,
                                        slot->released_fd);
}

static int wait_fence(struct device *device, VkFence fence, const char *label)
{
    VkResult vk_result = vkWaitForFences(device->handle, 1, &fence, VK_TRUE,
                                         FENCE_TIMEOUT_NS);

    if (vk_result == VK_TIMEOUT)
        return fail_message(label);
    if (vk_result != VK_SUCCESS)
        return fail_vk(label, vk_result);
    return 0;
}

static int initialize_image_layout(struct device *device, VkCommandBuffer command,
                                   VkImage image, VkAccessFlags destination_access,
                                   VkFence fence)
{
    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    VkImageMemoryBarrier barrier = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
        .srcAccessMask = 0,
        .dstAccessMask = destination_access,
        .oldLayout = VK_IMAGE_LAYOUT_UNDEFINED,
        .newLayout = VK_IMAGE_LAYOUT_GENERAL,
        .srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .image = image,
        .subresourceRange = {
            .aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
            .levelCount = 1,
            .layerCount = 1,
        },
    };
    VkSubmitInfo submit_info = {
        .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
        .commandBufferCount = 1,
        .pCommandBuffers = &command,
    };
    VkResult vk_result = vkResetCommandBuffer(command, 0);

    if (vk_result != VK_SUCCESS)
        return fail_vk("vkResetCommandBuffer(initial layout)", vk_result);
    vk_result = vkBeginCommandBuffer(command, &begin_info);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkBeginCommandBuffer(initial layout)", vk_result);
    vkCmdPipelineBarrier(command, VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
                         VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 0, NULL, 1,
                         &barrier);
    vk_result = vkEndCommandBuffer(command);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkEndCommandBuffer(initial layout)", vk_result);
    vk_result = vkQueueSubmit(device->queue, 1, &submit_info, fence);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkQueueSubmit(initial layout)", vk_result);
    return 0;
}

static int initialize_slot(struct context *context, uint32_t slot_index)
{
    struct slot *slot = &context->slots[slot_index];
    int result = initialize_image_layout(&context->producer,
                                         context->producer.commands[slot_index],
                                         slot->producer_image,
                                         VK_ACCESS_TRANSFER_WRITE_BIT,
                                         slot->producer_fence);
    if (result != 0)
        return result;
    /* Both images alias one allocation. Only the producer may discard
     * its previous contents. The consumer acquires GENERAL after ready. */
    return wait_fence(&context->producer, slot->producer_fence,
                      "producer initial-layout fence timed out after 5 seconds");
}

static void frame_rgba(uint32_t frame_id, float rgba[4])
{
    float id = (float)frame_id;

    rgba[0] = -0.25f - id;
    rgba[1] = 4.0f + id;
    rgba[2] = 0.50012f;
    rgba[3] = id;
}

static int record_producer_frame(struct context *context, uint32_t slot_index,
                                 int reacquire, uint32_t frame_id)
{
    struct slot *slot = &context->slots[slot_index];
    VkCommandBuffer command = context->producer.commands[slot_index];
    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    VkImageSubresourceRange range = {
        .aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .levelCount = 1,
        .layerCount = 1,
    };
    VkResult vk_result = vkResetCommandBuffer(command, 0);
    float rgba[4];

    if (vk_result != VK_SUCCESS)
        return fail_vk("vkResetCommandBuffer(producer frame)", vk_result);
    vk_result = vkBeginCommandBuffer(command, &begin_info);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkBeginCommandBuffer(producer frame)", vk_result);

    if (reacquire) {
        /* The released semaphore wait precedes this external-to-producer acquire. */
        VkImageMemoryBarrier acquire = {
            .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
            .srcAccessMask = 0,
            .dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT,
            .oldLayout = VK_IMAGE_LAYOUT_GENERAL,
            .newLayout = VK_IMAGE_LAYOUT_GENERAL,
            .srcQueueFamilyIndex = VK_QUEUE_FAMILY_EXTERNAL,
            .dstQueueFamilyIndex = context->queue_family,
            .image = slot->producer_image,
            .subresourceRange = range,
        };
        vkCmdPipelineBarrier(command, VK_PIPELINE_STAGE_TRANSFER_BIT,
                             VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 0, NULL, 1,
                             &acquire);
    }

    frame_rgba(frame_id, rgba);
    {
        VkClearColorValue clear = {
            .float32 = { rgba[0], rgba[1], rgba[2], rgba[3] },
        };
        vkCmdClearColorImage(command, slot->producer_image, VK_IMAGE_LAYOUT_GENERAL,
                             &clear, 1, &range);
    }

    /* Signal ready only after this release makes the clear available externally. */
    {
        VkImageMemoryBarrier release = {
            .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
            .srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT,
            .dstAccessMask = 0,
            .oldLayout = VK_IMAGE_LAYOUT_GENERAL,
            .newLayout = VK_IMAGE_LAYOUT_GENERAL,
            .srcQueueFamilyIndex = context->queue_family,
            .dstQueueFamilyIndex = VK_QUEUE_FAMILY_EXTERNAL,
            .image = slot->producer_image,
            .subresourceRange = range,
        };
        vkCmdPipelineBarrier(command, VK_PIPELINE_STAGE_TRANSFER_BIT,
                             VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 0, NULL, 1,
                             &release);
    }
    vk_result = vkEndCommandBuffer(command);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkEndCommandBuffer(producer frame)", vk_result);
    return 0;
}

static int record_consumer_frame(struct context *context, uint32_t slot_index)
{
    struct slot *slot = &context->slots[slot_index];
    VkCommandBuffer command = context->consumer.commands[slot_index];
    VkCommandBufferBeginInfo begin_info = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
    };
    VkImageSubresourceRange range = {
        .aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
        .levelCount = 1,
        .layerCount = 1,
    };
    VkResult vk_result = vkResetCommandBuffer(command, 0);

    if (vk_result != VK_SUCCESS)
        return fail_vk("vkResetCommandBuffer(consumer frame)", vk_result);
    vk_result = vkBeginCommandBuffer(command, &begin_info);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkBeginCommandBuffer(consumer frame)", vk_result);

    /* The ready wait and this acquire order the consumer copy after the clear. */
    {
        VkImageMemoryBarrier acquire = {
            .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
            .srcAccessMask = 0,
            .dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT,
            .oldLayout = VK_IMAGE_LAYOUT_GENERAL,
            .newLayout = VK_IMAGE_LAYOUT_GENERAL,
            .srcQueueFamilyIndex = VK_QUEUE_FAMILY_EXTERNAL,
            .dstQueueFamilyIndex = context->queue_family,
            .image = slot->consumer_image,
            .subresourceRange = range,
        };
        vkCmdPipelineBarrier(command, VK_PIPELINE_STAGE_TRANSFER_BIT,
                             VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 0, NULL, 1,
                             &acquire);
    }

    {
        VkBufferImageCopy copy = {
            .bufferOffset = 0,
            .bufferRowLength = 0,
            .bufferImageHeight = 0,
            .imageSubresource = {
                .aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
                .mipLevel = 0,
                .baseArrayLayer = 0,
                .layerCount = 1,
            },
            .imageExtent = { IMAGE_WIDTH, IMAGE_HEIGHT, 1 },
        };
        vkCmdCopyImageToBuffer(command, slot->consumer_image, VK_IMAGE_LAYOUT_GENERAL,
                               slot->readback, 1, &copy);
    }

    /* Return ownership before released is signaled; the next producer wait acquires it. */
    {
        VkImageMemoryBarrier release = {
            .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
            .srcAccessMask = VK_ACCESS_TRANSFER_READ_BIT,
            .dstAccessMask = 0,
            .oldLayout = VK_IMAGE_LAYOUT_GENERAL,
            .newLayout = VK_IMAGE_LAYOUT_GENERAL,
            .srcQueueFamilyIndex = context->queue_family,
            .dstQueueFamilyIndex = VK_QUEUE_FAMILY_EXTERNAL,
            .image = slot->consumer_image,
            .subresourceRange = range,
        };
        vkCmdPipelineBarrier(command, VK_PIPELINE_STAGE_TRANSFER_BIT,
                             VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, NULL, 0, NULL, 1,
                             &release);
    }
    vk_result = vkEndCommandBuffer(command);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkEndCommandBuffer(consumer frame)", vk_result);
    return 0;
}

static int verify_readback(struct context *context, struct slot *slot, uint32_t frame_id)
{
    void *mapping = NULL;
    VkResult vk_result;
    float expected[4];
    uint32_t pixel;
    int result = 0;

    /* Test-only oracle: this mapping is the sole GPU-to-host pixel readback. */
    vk_result = vkMapMemory(context->consumer.handle, slot->readback_memory, 0,
                            READBACK_SIZE, 0, &mapping);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkMapMemory(test oracle)", vk_result);

    frame_rgba(frame_id, expected);
    for (pixel = 0; pixel < PIXEL_COUNT; ++pixel) {
        const float *actual = (const float *)mapping + pixel * 4;
        if (memcmp(actual, expected, sizeof(expected)) != 0) {
            fprintf(stderr,
                    "FAIL: frame %u pixel %u: actual {% .9g, % .9g, % .9g, % .9g}, "
                    "expected {% .9g, % .9g, % .9g, % .9g}\n",
                    (unsigned)frame_id, (unsigned)pixel,
                    (double)actual[0], (double)actual[1],
                    (double)actual[2], (double)actual[3],
                    (double)expected[0], (double)expected[1],
                    (double)expected[2], (double)expected[3]);
            result = 1;
            break;
        }
    }
    vkUnmapMemory(context->consumer.handle, slot->readback_memory);
    return result;
}

static int run_frame(struct context *context, uint32_t slot_index, uint32_t round)
{
    struct slot *slot = &context->slots[slot_index];
    uint32_t frame_id = round * SLOT_COUNT + slot_index + 1;
    VkPipelineStageFlags wait_stage = VK_PIPELINE_STAGE_TRANSFER_BIT;
    VkResult vk_result;
    int result;

    vk_result = vkResetFences(context->producer.handle, 1, &slot->producer_fence);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkResetFences(producer frame)", vk_result);
    vk_result = vkResetFences(context->consumer.handle, 1, &slot->consumer_fence);
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkResetFences(consumer frame)", vk_result);

    result = record_producer_frame(context, slot_index, round != 0, frame_id);
    if (result != 0)
        return result;
    result = record_consumer_frame(context, slot_index);
    if (result != 0)
        return result;

    {
        VkSemaphore wait_semaphore = slot->producer_released;
        VkSemaphore signal_semaphore = slot->producer_ready;
        VkSubmitInfo submit_info = {
            .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
            .waitSemaphoreCount = round != 0 ? 1u : 0u,
            .pWaitSemaphores = &wait_semaphore,
            .pWaitDstStageMask = &wait_stage,
            .commandBufferCount = 1,
            .pCommandBuffers = &context->producer.commands[slot_index],
            .signalSemaphoreCount = 1,
            .pSignalSemaphores = &signal_semaphore,
        };
        vk_result = vkQueueSubmit(context->producer.queue, 1, &submit_info,
                                  slot->producer_fence);
    }
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkQueueSubmit(producer frame)", vk_result);

    {
        VkSemaphore wait_semaphore = slot->consumer_ready;
        VkSemaphore signal_semaphore = slot->consumer_released;
        VkSubmitInfo submit_info = {
            .sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
            .waitSemaphoreCount = 1,
            .pWaitSemaphores = &wait_semaphore,
            .pWaitDstStageMask = &wait_stage,
            .commandBufferCount = 1,
            .pCommandBuffers = &context->consumer.commands[slot_index],
            .signalSemaphoreCount = 1,
            .pSignalSemaphores = &signal_semaphore,
        };
        vk_result = vkQueueSubmit(context->consumer.queue, 1, &submit_info,
                                  slot->consumer_fence);
    }
    if (vk_result != VK_SUCCESS)
        return fail_vk("vkQueueSubmit(consumer frame)", vk_result);

    result = wait_fence(&context->producer, slot->producer_fence,
                        "producer frame fence timed out after 5 seconds");
    if (result != 0)
        return result;
    result = wait_fence(&context->consumer, slot->consumer_fence,
                        "consumer frame fence timed out after 5 seconds");
    if (result != 0)
        return result;
    return verify_readback(context, slot, frame_id);
}

static int setup_slot(struct context *context, struct slot *slot)
{
    int result = create_external_image(&context->producer, &slot->producer_image);
    if (result != 0)
        return result;
    result = create_external_image(&context->consumer, &slot->consumer_image);
    if (result != 0)
        return result;
    result = create_shared_memory(context, slot);
    if (result != 0)
        return result;
    result = create_readback_buffer(context, slot);
    if (result != 0)
        return result;
    return create_slot_semaphores(context, slot);
}

static int run_test(struct context *context)
{
    uint32_t slot_index;
    uint32_t round;
    int result;

    if (sizeof(float) != 4 || FLT_RADIX != 2 || FLT_MANT_DIG != 24 ||
        FLT_MAX_EXP != 128)
        return skip_machine("the host C float type is not IEEE-754 binary32");

    result = create_instance(context);
    if (result == 77)
        return skip_machine("Vulkan 1.2 instance creation is unavailable");
    if (result != 0)
        return result;
    result = select_physical_device(context);
    if (result == 77)
        return skip_machine("no physical device supports the required Vulkan FD interop");
    if (result != 0)
        return result;

    result = create_logical_device(context, &context->producer);
    if (result == 77)
        return skip_machine("producer external FD device creation is unavailable");
    if (result != 0)
        return result;
    result = create_logical_device(context, &context->consumer);
    if (result == 77)
        return skip_machine("consumer external FD device creation is unavailable");
    if (result != 0)
        return result;

    result = create_command_resources(context);
    if (result != 0)
        return result;
    for (slot_index = 0; slot_index < SLOT_COUNT; ++slot_index) {
        result = setup_slot(context, &context->slots[slot_index]);
        if (result == 77)
            return skip_machine("matching dedicated RGBA32F FD slots are unsupported");
        if (result != 0)
            return result;
    }
    for (slot_index = 0; slot_index < SLOT_COUNT; ++slot_index) {
        result = initialize_slot(context, slot_index);
        if (result != 0)
            return result;
    }

    for (round = 0; round < 2; ++round) {
        for (slot_index = 0; slot_index < SLOT_COUNT; ++slot_index) {
            result = run_frame(context, slot_index, round);
            if (result != 0)
                return result;
        }
    }
    return 0;
}

static int cleanup_context(struct context *context)
{
    uint32_t slot_index;
    int result = 0;

    if (context->producer.handle != VK_NULL_HANDLE) {
        VkResult vk_result = vkDeviceWaitIdle(context->producer.handle);
        if (vk_result != VK_SUCCESS)
            result = fail_vk("vkDeviceWaitIdle(producer cleanup)", vk_result);
    }
    if (context->consumer.handle != VK_NULL_HANDLE) {
        VkResult vk_result = vkDeviceWaitIdle(context->consumer.handle);
        if (vk_result != VK_SUCCESS)
            result = fail_vk("vkDeviceWaitIdle(consumer cleanup)", vk_result);
    }

    for (slot_index = 0; slot_index < SLOT_COUNT; ++slot_index) {
        struct slot *slot = &context->slots[slot_index];

        if (close_owned_fd(&slot->memory_fd) != 0)
            result = 1;
        if (close_owned_fd(&slot->ready_fd) != 0)
            result = 1;
        if (close_owned_fd(&slot->released_fd) != 0)
            result = 1;

        if (context->producer.handle != VK_NULL_HANDLE) {
            if (slot->producer_fence != VK_NULL_HANDLE)
                vkDestroyFence(context->producer.handle, slot->producer_fence, NULL);
            if (slot->producer_ready != VK_NULL_HANDLE)
                vkDestroySemaphore(context->producer.handle, slot->producer_ready, NULL);
            if (slot->producer_released != VK_NULL_HANDLE)
                vkDestroySemaphore(context->producer.handle, slot->producer_released, NULL);
            if (slot->producer_image != VK_NULL_HANDLE)
                vkDestroyImage(context->producer.handle, slot->producer_image, NULL);
            if (slot->producer_memory != VK_NULL_HANDLE)
                vkFreeMemory(context->producer.handle, slot->producer_memory, NULL);
        }
        if (context->consumer.handle != VK_NULL_HANDLE) {
            if (slot->consumer_fence != VK_NULL_HANDLE)
                vkDestroyFence(context->consumer.handle, slot->consumer_fence, NULL);
            if (slot->consumer_ready != VK_NULL_HANDLE)
                vkDestroySemaphore(context->consumer.handle, slot->consumer_ready, NULL);
            if (slot->consumer_released != VK_NULL_HANDLE)
                vkDestroySemaphore(context->consumer.handle, slot->consumer_released, NULL);
            if (slot->consumer_image != VK_NULL_HANDLE)
                vkDestroyImage(context->consumer.handle, slot->consumer_image, NULL);
            if (slot->consumer_memory != VK_NULL_HANDLE)
                vkFreeMemory(context->consumer.handle, slot->consumer_memory, NULL);
            if (slot->readback != VK_NULL_HANDLE)
                vkDestroyBuffer(context->consumer.handle, slot->readback, NULL);
            if (slot->readback_memory != VK_NULL_HANDLE)
                vkFreeMemory(context->consumer.handle, slot->readback_memory, NULL);
        }
    }

    if (context->producer.handle != VK_NULL_HANDLE) {
        if (context->producer.command_pool != VK_NULL_HANDLE)
            vkDestroyCommandPool(context->producer.handle,
                                 context->producer.command_pool, NULL);
        vkDestroyDevice(context->producer.handle, NULL);
    }
    if (context->consumer.handle != VK_NULL_HANDLE) {
        if (context->consumer.command_pool != VK_NULL_HANDLE)
            vkDestroyCommandPool(context->consumer.handle,
                                 context->consumer.command_pool, NULL);
        vkDestroyDevice(context->consumer.handle, NULL);
    }
    if (context->instance != VK_NULL_HANDLE)
        vkDestroyInstance(context->instance, NULL);
    return result;
}

int main(void)
{
    struct context context;
    uint32_t slot_index;
    int result;
    int cleanup_result;

    memset(&context, 0, sizeof(context));
    for (slot_index = 0; slot_index < SLOT_COUNT; ++slot_index) {
        context.slots[slot_index].memory_fd = -1;
        context.slots[slot_index].ready_fd = -1;
        context.slots[slot_index].released_fd = -1;
    }

    result = run_test(&context);
    cleanup_result = cleanup_context(&context);
    if (cleanup_result != 0)
        result = cleanup_result;
    if (result == 0)
        puts("PASS: 2 Vulkan devices, 3 shared slots, 2 rounds; exact RGBA32F verified.");
    return result;
}
