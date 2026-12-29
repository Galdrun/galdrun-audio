/* SPDX-License-Identifier: GPL-2.0-only */
/* PCM component for boards whose analog and digital output each have a serial
 * port and a DMA channel of their own (Connector 1 and 3). The card has three
 * PCMs: 0 "Analog + Digital", 1 "Analog", 2 "Digital". The first plays one
 * buffer on both: one cyclic transfer per output, started and stopped together,
 * the position from the analog one. An output plays for one PCM at a time. */
#include <linux/dmaengine.h>
#include <linux/mutex.h>
#include <linux/of_dma.h>
#include <sound/dmaengine_pcm.h>
#include <sound/pcm_params.h>
#include <sound/soc.h>

#define GALDRUN_OUTPUTS 2
#define GALDRUN_LINKS 3

struct galdrun_outputs {
    struct snd_soc_dai_link links[GALDRUN_LINKS];
    struct snd_soc_dai_link_component cpus[GALDRUN_OUTPUTS], codecs[GALDRUN_OUTPUTS], platform;
    struct dma_chan *dma[GALDRUN_OUTPUTS];
    dma_cookie_t cookie[GALDRUN_OUTPUTS];
    const struct snd_pcm_hardware *hardware;
    unsigned int dma_align; /* bytes, of a period and the buffer */
    size_t buffer_bytes;
    struct mutex lock;
    unsigned int busy; /* outputs with an open PCM, one bit each */
};

/* Each driver's own: the outputs in its card's data. */
static struct galdrun_outputs *galdrun_outputs_from(struct snd_soc_card *card);

/* A link's id is the set of outputs it plays on, one bit each. */
static unsigned int galdrun_link_outputs(struct snd_pcm_substream *substream)
{
    return snd_soc_substream_to_rtd(substream)->dai_link->id;
}

static int galdrun_pcm_open(struct snd_soc_component *component,
                            struct snd_pcm_substream *substream)
{
    struct galdrun_outputs *outputs = galdrun_outputs_from(component->card);
    unsigned int mask = galdrun_link_outputs(substream);
    int ret;

    if (substream->stream != SNDRV_PCM_STREAM_PLAYBACK)
        return -EINVAL;
    snd_soc_set_runtime_hwparams(substream, outputs->hardware);
    ret = snd_pcm_hw_constraint_step(substream->runtime, 0,
                                     SNDRV_PCM_HW_PARAM_PERIOD_BYTES, outputs->dma_align);
    if (ret >= 0)
        ret = snd_pcm_hw_constraint_step(substream->runtime, 0,
                                         SNDRV_PCM_HW_PARAM_BUFFER_BYTES, outputs->dma_align);
    if (ret >= 0)
        ret = snd_pcm_hw_constraint_integer(substream->runtime, SNDRV_PCM_HW_PARAM_PERIODS);
    if (ret < 0)
        return ret;
    mutex_lock(&outputs->lock);
    if (outputs->busy & mask)
        ret = -EBUSY;
    else
        outputs->busy |= mask;
    mutex_unlock(&outputs->lock);
    return ret < 0 ? ret : 0;
}

static int galdrun_pcm_close(struct snd_soc_component *component,
                             struct snd_pcm_substream *substream)
{
    struct galdrun_outputs *outputs = galdrun_outputs_from(component->card);

    mutex_lock(&outputs->lock);
    outputs->busy &= ~galdrun_link_outputs(substream);
    mutex_unlock(&outputs->lock);
    return 0;
}

static int galdrun_pcm_hw_params(struct snd_soc_component *component,
                                 struct snd_pcm_substream *substream,
                                 struct snd_pcm_hw_params *params)
{
    struct galdrun_outputs *outputs = galdrun_outputs_from(component->card);
    struct snd_soc_pcm_runtime *rtd = snd_soc_substream_to_rtd(substream);
    unsigned int mask = galdrun_link_outputs(substream);
    int i, cpu = 0, ret;

    /* After the serial ports' own hw_params, which set their FIFO burst. */
    for (i = 0; i < GALDRUN_OUTPUTS; i++) {
        struct dma_slave_config config = { };

        if (!(mask & BIT(i)))
            continue;
        ret = snd_hwparams_to_dma_slave_config(substream, params, &config);
        if (ret)
            return ret;
        snd_dmaengine_pcm_set_config_from_dai_data(substream,
            snd_soc_dai_get_dma_data(snd_soc_rtd_to_cpu(rtd, cpu), substream), &config);
        ret = dmaengine_slave_config(outputs->dma[i], &config);
        if (ret)
            return ret;
        cpu++;
    }
    return 0;
}

static void galdrun_pcm_period(void *data)
{
    snd_pcm_period_elapsed(data);
}

static void galdrun_pcm_stop(struct galdrun_outputs *outputs, unsigned int mask)
{
    int i;

    for (i = 0; i < GALDRUN_OUTPUTS; i++)
        if (mask & BIT(i))
            dmaengine_terminate_async(outputs->dma[i]);
}

static int galdrun_pcm_start(struct galdrun_outputs *outputs, struct snd_pcm_substream *substream)
{
    unsigned int mask = galdrun_link_outputs(substream);
    int i, clock = __ffs(mask);

    for (i = 0; i < GALDRUN_OUTPUTS; i++) {
        struct dma_async_tx_descriptor *desc;

        if (!(mask & BIT(i)))
            continue;
        desc = dmaengine_prep_dma_cyclic(outputs->dma[i], substream->runtime->dma_addr,
            snd_pcm_lib_buffer_bytes(substream), snd_pcm_lib_period_bytes(substream),
            DMA_MEM_TO_DEV, i == clock ? DMA_PREP_INTERRUPT | DMA_CTRL_ACK : DMA_CTRL_ACK);
        if (!desc)
            goto fail;
        if (i == clock) {
            desc->callback = galdrun_pcm_period;
            desc->callback_param = substream;
        }
        outputs->cookie[i] = dmaengine_submit(desc);
        if (dma_submit_error(outputs->cookie[i]))
            goto fail;
    }
    for (i = 0; i < GALDRUN_OUTPUTS; i++)
        if (mask & BIT(i))
            dma_async_issue_pending(outputs->dma[i]);
    return 0;
fail:
    galdrun_pcm_stop(outputs, mask);
    return -ENOMEM;
}

static int galdrun_pcm_trigger(struct snd_soc_component *component,
                               struct snd_pcm_substream *substream, int cmd)
{
    struct galdrun_outputs *outputs = galdrun_outputs_from(component->card);

    switch (cmd) {
    case SNDRV_PCM_TRIGGER_START:
    case SNDRV_PCM_TRIGGER_RESUME:
        return galdrun_pcm_start(outputs, substream);
    case SNDRV_PCM_TRIGGER_STOP:
    case SNDRV_PCM_TRIGGER_SUSPEND:
        galdrun_pcm_stop(outputs, galdrun_link_outputs(substream));
        return 0;
    }
    return -EINVAL;
}

static snd_pcm_uframes_t galdrun_pcm_pointer(struct snd_soc_component *component,
                                             struct snd_pcm_substream *substream)
{
    struct galdrun_outputs *outputs = galdrun_outputs_from(component->card);
    int clock = __ffs(galdrun_link_outputs(substream));
    unsigned int buffer = snd_pcm_lib_buffer_bytes(substream);
    struct dma_tx_state state;
    unsigned int position = 0;

    if (dmaengine_tx_status(outputs->dma[clock], outputs->cookie[clock], &state) != DMA_ERROR &&
        state.residue && state.residue <= buffer)
        position = buffer - state.residue;
    return bytes_to_frames(substream->runtime, position);
}

static int galdrun_pcm_sync_stop(struct snd_soc_component *component,
                                 struct snd_pcm_substream *substream)
{
    struct galdrun_outputs *outputs = galdrun_outputs_from(component->card);
    unsigned int mask = galdrun_link_outputs(substream);
    int i;

    for (i = 0; i < GALDRUN_OUTPUTS; i++)
        if (mask & BIT(i))
            dmaengine_synchronize(outputs->dma[i]);
    return 0;
}

static int galdrun_pcm_construct(struct snd_soc_component *component,
                                 struct snd_soc_pcm_runtime *rtd)
{
    struct galdrun_outputs *outputs = galdrun_outputs_from(component->card);
    struct snd_pcm_substream *substream =
        rtd->pcm->streams[SNDRV_PCM_STREAM_PLAYBACK].substream;

    /* Without ASoC's codec suffix: the client tells the outputs apart by it. */
    strscpy(rtd->pcm->name, rtd->dai_link->name, sizeof(rtd->pcm->name));
    if (substream)
        snd_pcm_set_managed_buffer(substream, SNDRV_DMA_TYPE_DEV, outputs->dma[0]->device->dev,
                                   outputs->buffer_bytes, outputs->hardware->buffer_bytes_max);
    return 0;
}

static const struct snd_soc_component_driver galdrun_pcm_component = {
    .name = "galdrun-pcm",
    .open = galdrun_pcm_open,
    .close = galdrun_pcm_close,
    .hw_params = galdrun_pcm_hw_params,
    .trigger = galdrun_pcm_trigger,
    .pointer = galdrun_pcm_pointer,
    .sync_stop = galdrun_pcm_sync_stop,
    .pcm_construct = galdrun_pcm_construct,
};

static void galdrun_outputs_release(void *data)
{
    struct galdrun_outputs *outputs = data;
    int i;

    for (i = 0; i < GALDRUN_OUTPUTS; i++) {
        if (outputs->dma[i])
            dma_release_channel(outputs->dma[i]);
        of_node_put(outputs->cpus[i].of_node);
        of_node_put(outputs->codecs[i].of_node);
    }
}

/* Reads "audio-cpu" and "audio-codec" (analog, digital), requests the DMA
 * channels and fills the three links; the caller has set the hardware, the
 * alignment, the buffer size and the codecs' DAI names.
 * The channels come straight from the serial ports' device-tree nodes:
 * dma_request_chan() on their devices would add a second "dma:tx" sysfs link,
 * which may already exist (a warning with a stack trace at every boot). */
static int galdrun_outputs_init(struct device *dev, struct galdrun_outputs *outputs,
                                const struct snd_soc_ops *ops)
{
    static const char * const names[GALDRUN_LINKS] = { "Analog + Digital", "Analog", "Digital" };
    static const unsigned int masks[GALDRUN_LINKS] = { 3, 1, 2 };
    int i, ret;

    mutex_init(&outputs->lock);
    for (i = 0; i < GALDRUN_OUTPUTS; i++) {
        outputs->cpus[i].of_node = of_parse_phandle(dev->of_node, "audio-cpu", i);
        outputs->codecs[i].of_node = of_parse_phandle(dev->of_node, "audio-codec", i);
    }
    ret = devm_add_action_or_reset(dev, galdrun_outputs_release, outputs);
    if (ret)
        return ret;
    for (i = 0; i < GALDRUN_OUTPUTS; i++) {
        struct dma_chan *channel;

        if (!outputs->cpus[i].of_node || !outputs->codecs[i].of_node)
            return -EINVAL;
        channel = of_dma_request_slave_channel(outputs->cpus[i].of_node, "tx");
        if (IS_ERR(channel))
            return dev_err_probe(dev, PTR_ERR(channel), "output %d: DMA unavailable\n", i);
        outputs->dma[i] = channel;
    }
    outputs->platform.of_node = dev->of_node;
    for (i = 0; i < GALDRUN_LINKS; i++) {
        struct snd_soc_dai_link *link = &outputs->links[i];
        int first = __ffs(masks[i]);

        link->name = names[i];
        link->stream_name = names[i];
        link->id = masks[i];
        link->cpus = &outputs->cpus[first];
        link->num_cpus = hweight32(masks[i]);
        link->codecs = &outputs->codecs[first];
        link->num_codecs = hweight32(masks[i]);
        link->platforms = &outputs->platform;
        link->num_platforms = 1;
        link->playback_only = 1;
        link->dai_fmt = SND_SOC_DAIFMT_I2S | SND_SOC_DAIFMT_NB_NF | SND_SOC_DAIFMT_CBC_CFC;
        link->ops = ops;
    }
    return devm_snd_soc_register_component(dev, &galdrun_pcm_component, NULL, 0);
}
