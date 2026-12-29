// SPDX-License-Identifier: GPL-2.0-only
/* Connector 1 audio: SSP1 to the CS4270 (analog) and SSP2 to the AK4104 (S/PDIF),
 * both clocked by one MAX9485 output at 256 times the sample rate. A 12-bit DAC
 * on the MAX9485's crystal tuning input shifts that clock a little. */
#include <linux/iio/consumer.h>
#include <linux/module.h>
#include <linux/platform_device.h>
#include "galdrun-outputs.h"

struct connector1_audio {
    struct snd_soc_card card;
    struct galdrun_outputs outputs;
    struct mutex lock;
    unsigned int rate;
    unsigned int configured; /* outputs with hw_params applied, one bit each */
    struct iio_channel *tune;
    int drift;
};

static struct galdrun_outputs *galdrun_outputs_from(struct snd_soc_card *card)
{
    struct connector1_audio *priv = snd_soc_card_get_drvdata(card);
    return &priv->outputs;
}

static const unsigned int connector1_rates[] = { 32000, 44100, 48000, 88200, 96000 };
static const struct snd_pcm_hw_constraint_list connector1_rate_list = {
    .count = ARRAY_SIZE(connector1_rates), .list = connector1_rates,
};

static int connector1_startup(struct snd_pcm_substream *substream)
{
    int ret = snd_pcm_hw_constraint_single(substream->runtime, SNDRV_PCM_HW_PARAM_CHANNELS, 2);

    if (ret < 0)
        return ret;
    return snd_pcm_hw_constraint_list(substream->runtime, 0, SNDRV_PCM_HW_PARAM_RATE,
                                      &connector1_rate_list);
}

static int connector1_hw_params(struct snd_pcm_substream *substream,
                                struct snd_pcm_hw_params *params)
{
    struct snd_soc_pcm_runtime *rtd = snd_soc_substream_to_rtd(substream);
    struct connector1_audio *priv = snd_soc_card_get_drvdata(rtd->card);
    unsigned int mask = galdrun_link_outputs(substream), rate = params_rate(params);
    struct snd_soc_dai *dai;
    int i, ret = 0;

    mutex_lock(&priv->lock);
    /* The outputs share the clock: the other one's rate must not change. */
    if ((priv->configured & ~mask) && priv->rate != rate) {
        ret = -EBUSY;
        goto out;
    }
    for_each_rtd_codec_dais(rtd, i, dai) {
        ret = snd_soc_dai_set_sysclk(dai, 0, rate * 256, SND_SOC_CLOCK_IN);
        if (ret && ret != -ENOTSUPP) /* the AK4104 has none to set */
            goto out;
    }
    for_each_rtd_cpu_dais(rtd, i, dai) {
        ret = snd_soc_dai_set_sysclk(dai, 0, rate * 256, SND_SOC_CLOCK_OUT);
        if (ret)
            goto out;
    }
    priv->rate = rate;
    priv->configured |= mask;
out:
    mutex_unlock(&priv->lock);
    return ret;
}

static int connector1_hw_free(struct snd_pcm_substream *substream)
{
    struct snd_soc_pcm_runtime *rtd = snd_soc_substream_to_rtd(substream);
    struct connector1_audio *priv = snd_soc_card_get_drvdata(rtd->card);

    mutex_lock(&priv->lock);
    priv->configured &= ~galdrun_link_outputs(substream);
    mutex_unlock(&priv->lock);
    return 0;
}

static const struct snd_soc_ops connector1_ops = {
    .startup = connector1_startup, .hw_params = connector1_hw_params, .hw_free = connector1_hw_free,
};

/* DAC values and how much slower than at mid-scale the clock then runs, in ppm.
 * Measured on one Connector 1; the drift correction is a closed loop, so
 * another crystal's curve only changes its gain. The vendor uses the same
 * range and mid-scale. */
static const struct { int code, ppm; } connector1_tuning[] = {
    { 0, 70 }, { 1024, 34 }, { 2048, 0 }, { 3072, -44 }, { 4095, -67 },
};
#define CONNECTOR1_DRIFT_MIN (-67)
#define CONNECTOR1_DRIFT_MAX 70

static int connector1_set_drift(struct connector1_audio *priv, int drift)
{
    int i = 1, code;

    while (drift < connector1_tuning[i].ppm)
        i++;
    code = connector1_tuning[i].code -
           (connector1_tuning[i].code - connector1_tuning[i - 1].code) *
           (drift - connector1_tuning[i].ppm) /
           (connector1_tuning[i - 1].ppm - connector1_tuning[i].ppm);
    return iio_write_channel_raw(priv->tune, code);
}

static int connector1_drift_info(struct snd_kcontrol *control, struct snd_ctl_elem_info *info)
{
    info->type = SNDRV_CTL_ELEM_TYPE_INTEGER;
    info->count = 1;
    info->value.integer.min = CONNECTOR1_DRIFT_MIN;
    info->value.integer.max = CONNECTOR1_DRIFT_MAX;
    return 0;
}

static int connector1_drift_get(struct snd_kcontrol *control, struct snd_ctl_elem_value *value)
{
    struct connector1_audio *priv = snd_soc_card_get_drvdata(snd_kcontrol_chip(control));

    mutex_lock(&priv->lock);
    value->value.integer.value[0] = priv->drift;
    mutex_unlock(&priv->lock);
    return 0;
}

static int connector1_drift_put(struct snd_kcontrol *control, struct snd_ctl_elem_value *value)
{
    struct connector1_audio *priv = snd_soc_card_get_drvdata(snd_kcontrol_chip(control));
    long drift = value->value.integer.value[0];
    int ret = 0;

    if (drift < CONNECTOR1_DRIFT_MIN || drift > CONNECTOR1_DRIFT_MAX)
        return -EINVAL;
    mutex_lock(&priv->lock);
    if (drift != priv->drift) {
        ret = connector1_set_drift(priv, drift);
        if (ret >= 0) {
            priv->drift = drift;
            ret = 1;
        }
    }
    mutex_unlock(&priv->lock);
    return ret;
}

/* As on the Connector 2 and 3: positive lowers the physical clock. */
static const struct snd_kcontrol_new connector1_controls[] = {
    { .iface = SNDRV_CTL_ELEM_IFACE_MIXER, .name = "Drift compensator",
      .info = connector1_drift_info, .get = connector1_drift_get, .put = connector1_drift_put },
};

/* As mainline's pxa2xx-pcm-lib. */
static const struct snd_pcm_hardware connector1_hardware = {
    .info = SNDRV_PCM_INFO_MMAP | SNDRV_PCM_INFO_MMAP_VALID | SNDRV_PCM_INFO_INTERLEAVED,
    .formats = SNDRV_PCM_FMTBIT_S16_LE | SNDRV_PCM_FMTBIT_S24_LE | SNDRV_PCM_FMTBIT_S32_LE,
    .period_bytes_min = 32, .period_bytes_max = 8192 - 32,
    .periods_min = 1, .periods_max = 256,
    .buffer_bytes_max = 128 * 1024, .fifo_size = 32,
};

static int connector1_probe(struct platform_device *pdev)
{
    struct device *dev = &pdev->dev;
    struct connector1_audio *priv = devm_kzalloc(dev, sizeof(*priv), GFP_KERNEL);
    int ret;

    if (!priv)
        return -ENOMEM;
    mutex_init(&priv->lock);
    priv->tune = devm_iio_channel_get(dev, "clock-tune");
    if (IS_ERR(priv->tune))
        return dev_err_probe(dev, PTR_ERR(priv->tune), "clock tuning unavailable\n");
    /* The DAC starts at 0 V, the slowest clock. */
    ret = connector1_set_drift(priv, 0);
    if (ret < 0)
        return dev_err_probe(dev, ret, "cannot set the clock tuning\n");
    priv->outputs.hardware = &connector1_hardware;
    /* The PXA's DMA loses samples when its count is no multiple of the burst. */
    priv->outputs.dma_align = 32;
    priv->outputs.buffer_bytes = connector1_hardware.buffer_bytes_max;
    priv->outputs.codecs[0].dai_name = "cs4270-hifi";
    priv->outputs.codecs[1].dai_name = "ak4104-hifi";
    priv->card.owner = THIS_MODULE;
    priv->card.dev = dev;
    priv->card.name = "Raumfeld Connector";
    priv->card.dai_link = priv->outputs.links;
    priv->card.num_links = GALDRUN_LINKS;
    priv->card.controls = connector1_controls;
    priv->card.num_controls = ARRAY_SIZE(connector1_controls);
    snd_soc_card_set_drvdata(&priv->card, priv);
    ret = galdrun_outputs_init(dev, &priv->outputs, &connector1_ops);
    return ret ? ret : devm_snd_soc_register_card(dev, &priv->card);
}

static const struct of_device_id connector1_match[] = {
    { .compatible = "galdrun,connector1-audio" }, { }
};
MODULE_DEVICE_TABLE(of, connector1_match);
static struct platform_driver connector1_driver = {
    .probe = connector1_probe,
    .driver = { .name = "galdrun-connector1-audio", .of_match_table = connector1_match },
};
module_platform_driver(connector1_driver);
MODULE_DESCRIPTION("Galdrun Connector 1 audio");
MODULE_LICENSE("GPL");
