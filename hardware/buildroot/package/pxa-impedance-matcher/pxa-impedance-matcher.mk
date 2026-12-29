# The revision Teufel's own connect.img uses.
PXA_IMPEDANCE_MATCHER_VERSION = 9397d5da4be071bffe7cbaac51ccd28683d192c4
PXA_IMPEDANCE_MATCHER_SITE = $(call github,zonque,pxa-impedance-matcher,$(PXA_IMPEDANCE_MATCHER_VERSION))
PXA_IMPEDANCE_MATCHER_LICENSE = GPL-2.0
PXA_IMPEDANCE_MATCHER_LICENSE_FILES = LICENSE
$(eval $(generic-package))
